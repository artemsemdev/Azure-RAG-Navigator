namespace RAGNavigator.Knowledge.Search.Postgres;

internal static class PostgresVectorMigration
{
    internal const string Sql = """
        ALTER TABLE knowledge_index ADD COLUMN active_profile text NOT NULL
            DEFAULT 'qwen3-embedding:0.6b.1024.v1-heading-chars.halfvec',
            ADD COLUMN previous_profile text;
        UPDATE knowledge_index SET previous_profile = active_profile WHERE previous_version IS NOT NULL;

        CREATE FUNCTION configure_knowledge_vectors(target regclass, dimensions integer, compressed boolean, profile text)
        RETURNS void LANGUAGE plpgsql SET search_path = public, pg_temp AS $$
        DECLARE
            indexed_expression text;
            vector_index text;
        BEGIN
            IF dimensions NOT IN (512, 768, 1024) THEN
                RAISE EXCEPTION 'Unsupported Knowledge vector dimensions';
            END IF;
            vector_index := format('%s_%s_hnsw', target, left(md5(profile), 12));
            IF compressed THEN
                indexed_expression := format('(binary_quantize(embedding_full)::bit(%s)) bit_hamming_ops', dimensions);
                EXECUTE format('ALTER TABLE %s ADD CHECK (embedding_full IS NOT NULL AND vector_dims(embedding_full) = %s)',
                    target, dimensions);
            ELSE
                indexed_expression := format('(embedding::halfvec(%s)) halfvec_cosine_ops', dimensions);
                EXECUTE format('ALTER TABLE %s ADD CHECK (embedding_full IS NULL)', target);
            END IF;
            EXECUTE format('ALTER TABLE %s ADD CHECK (vector_dims(embedding) = %s)', target, dimensions);
            EXECUTE format('CREATE INDEX %I ON %s USING hnsw (%s) WITH (m = 16, ef_construction = 96)',
                vector_index, target, indexed_expression);
        END;
        $$;

        DO $migration$
        DECLARE
            current_table regclass;
            old_index regclass;
        BEGIN
            DROP VIEW chunk;
            FOR current_table IN SELECT to_regclass(format('chunk_v%s', version_number))
                FROM knowledge_index CROSS JOIN LATERAL
                    (VALUES (active_version), (previous_version)) AS versions(version_number)
                WHERE version_number IS NOT NULL
            LOOP
                FOR old_index IN SELECT i.indexrelid::regclass
                    FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid
                    JOIN pg_am a ON a.oid = c.relam
                    WHERE i.indrelid = current_table AND a.amname = 'hnsw'
                LOOP
                    EXECUTE format('DROP INDEX %s', old_index);
                END LOOP;
                EXECUTE format('ALTER TABLE %s ALTER COLUMN embedding TYPE halfvec, ADD COLUMN embedding_full vector', current_table);
                PERFORM configure_knowledge_vectors(current_table, 1024, false,
                    'qwen3-embedding:0.6b.1024.v1-heading-chars.halfvec');
            END LOOP;
            SELECT to_regclass(format('chunk_v%s', active_version)) INTO current_table FROM knowledge_index;
            EXECUTE format('CREATE VIEW chunk AS SELECT * FROM %s', current_table);
        END;
        $migration$;

        CREATE FUNCTION prepare_knowledge_index() RETURNS bigint
        LANGUAGE plpgsql SET search_path = public, pg_temp AS $$
        DECLARE
            catalog knowledge_index%ROWTYPE;
        BEGIN
            SELECT * INTO STRICT catalog FROM knowledge_index;
            EXECUTE format('CREATE TEMP TABLE chunk (LIKE %I INCLUDING DEFAULTS INCLUDING GENERATED) ON COMMIT DROP',
                format('chunk_v%s', catalog.active_version));
            ALTER TABLE pg_temp.chunk ADD PRIMARY KEY (chunk_id);
            CREATE TEMP TABLE knowledge_document (source_id text PRIMARY KEY, content_hash text NOT NULL) ON COMMIT DROP;
            RETURN catalog.revision;
        END;
        $$;

        CREATE FUNCTION publish_knowledge_index(expected_revision bigint, profile text, dimensions integer, compressed boolean)
        RETURNS integer LANGUAGE plpgsql SET search_path = public, pg_temp AS $$
        DECLARE
            catalog knowledge_index%ROWTYPE;
            next_chunks text;
            next_documents text;
            columns text;
        BEGIN
            SELECT * INTO STRICT catalog FROM knowledge_index FOR UPDATE;
            IF catalog.revision <> expected_revision THEN
                RAISE EXCEPTION 'Knowledge index changed during rebuild. Retry against the active index.';
            END IF;
            next_chunks := format('chunk_v%s', catalog.next_version);
            next_documents := format('knowledge_document_v%s', catalog.next_version);
            EXECUTE format('CREATE TABLE %I (LIKE pg_temp.chunk INCLUDING ALL)', next_chunks);
            EXECUTE format('CREATE TABLE %I (LIKE pg_temp.knowledge_document INCLUDING ALL)', next_documents);
            SELECT string_agg(quote_ident(attname), ', ' ORDER BY attnum) INTO columns
            FROM pg_attribute WHERE attrelid = 'pg_temp.chunk'::regclass AND attnum > 0
                AND NOT attisdropped AND attgenerated = '';
            EXECUTE format('INSERT INTO %I (%s) SELECT %s FROM pg_temp.chunk', next_chunks, columns, columns);
            EXECUTE format('INSERT INTO %I SELECT * FROM pg_temp.knowledge_document', next_documents);
            PERFORM configure_knowledge_vectors(to_regclass(next_chunks), dimensions, compressed, profile);
            EXECUTE format('CREATE INDEX ON %I USING gin (indexed_terms)', next_chunks);
            EXECUTE format('CREATE INDEX ON %I USING gin (acl_groups)', next_chunks);
            EXECUTE format('CREATE INDEX ON %I (doc_type)', next_chunks);
            EXECUTE format('CREATE INDEX ON %I (superseded_by) WHERE superseded_by IS NOT NULL', next_chunks);

            EXECUTE format('CREATE OR REPLACE VIEW chunk AS SELECT * FROM %I', next_chunks);
            EXECUTE format('CREATE OR REPLACE VIEW knowledge_document AS SELECT * FROM %I', next_documents);
            IF catalog.previous_version IS NOT NULL THEN
                EXECUTE format('DROP TABLE %I, %I', format('chunk_v%s', catalog.previous_version),
                    format('knowledge_document_v%s', catalog.previous_version));
            END IF;
            UPDATE knowledge_index SET active_version = catalog.next_version, active_profile = profile,
                previous_version = catalog.active_version, previous_profile = catalog.active_profile,
                next_version = catalog.next_version + 1, revision = catalog.revision + 1;
            RETURN catalog.next_version;
        END;
        $$;
        """;
}
