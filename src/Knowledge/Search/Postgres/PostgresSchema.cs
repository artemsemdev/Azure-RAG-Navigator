using Npgsql;

namespace RAGNavigator.Knowledge.Search.Postgres;

internal static class PostgresSchema
{
    private const int Version = 9;

    private const string InitialMigration = """
        CREATE EXTENSION IF NOT EXISTS vector;
        CREATE TABLE chunk (
            chunk_id text PRIMARY KEY,
            source_id text NOT NULL,
            file_name text NOT NULL,
            title text NOT NULL,
            section text NOT NULL,
            chunk_index integer NOT NULL,
            content text NOT NULL,
            doc_type text NOT NULL,
            status text NOT NULL,
            acl_groups text[] NOT NULL,
            embedding halfvec(1024) NOT NULL,
            search_terms tsvector GENERATED ALWAYS AS (
                setweight(to_tsvector('english', title), 'A') ||
                setweight(to_tsvector('english', section), 'A') ||
                setweight(to_tsvector('english', content), 'B')
            ) STORED
        );
        CREATE INDEX chunk_embedding_hnsw ON chunk USING hnsw (embedding halfvec_cosine_ops);
        CREATE INDEX chunk_search_terms_gin ON chunk USING gin (search_terms);
        CREATE INDEX chunk_acl_groups_gin ON chunk USING gin (acl_groups);
        """;

    private const string LifecycleMigration = """
        DO $migration$
        DECLARE
            version_number integer;
            current_table text;
        BEGIN
            FOR version_number IN
                SELECT active_version FROM knowledge_index
                UNION SELECT previous_version FROM knowledge_index WHERE previous_version IS NOT NULL
            LOOP
                current_table := format('chunk_v%s', version_number);
                EXECUTE format('ALTER TABLE %I ADD COLUMN document_reference text,
                    ADD COLUMN superseded_by text, ADD COLUMN last_reviewed date', current_table);
                EXECUTE format('CREATE INDEX ON %I (superseded_by) WHERE superseded_by IS NOT NULL', current_table);
            END LOOP;

            SELECT format('chunk_v%s', active_version) INTO current_table FROM knowledge_index;
            EXECUTE format('CREATE OR REPLACE VIEW chunk AS SELECT * FROM %I', current_table);
        END;
        $migration$;
        """ + PostgresIndexAliases.BuildFunction;

    private const string StructureMigration = """
        DO $migration$
        DECLARE
            version_number integer;
            current_table text;
        BEGIN
            FOR version_number IN
                SELECT active_version FROM knowledge_index
                UNION SELECT previous_version FROM knowledge_index WHERE previous_version IS NOT NULL
            LOOP
                current_table := format('chunk_v%s', version_number);
                EXECUTE format('ALTER TABLE %I ADD COLUMN indexed_text text, ADD COLUMN section_path text[],
                    ADD COLUMN parent_id text, ADD COLUMN parent_text text, ADD COLUMN previous_chunk_id text,
                    ADD COLUMN next_chunk_id text, ADD COLUMN chunking_strategy text NOT NULL DEFAULT ''v1-heading-chars'',
                    ADD COLUMN indexed_terms tsvector GENERATED ALWAYS AS (
                        setweight(to_tsvector(''english'', title), ''A'') ||
                        setweight(to_tsvector(''english'', section), ''A'') ||
                        setweight(to_tsvector(''english'', COALESCE(indexed_text, content)), ''B'')
                    ) STORED', current_table);
                EXECUTE format('CREATE INDEX ON %I USING gin (indexed_terms)', current_table);
            END LOOP;

            SELECT format('chunk_v%s', active_version) INTO current_table FROM knowledge_index;
            EXECUTE format('CREATE OR REPLACE VIEW chunk AS SELECT * FROM %I', current_table);
        END;
        $migration$;
        """;

    public static async Task ApplyAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT pg_advisory_xact_lock(468239453);
            CREATE TABLE IF NOT EXISTS knowledge_schema (version integer PRIMARY KEY);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
        command.CommandText = "SELECT COALESCE(max(version), 0) FROM knowledge_schema";
        var current = (int)(await command.ExecuteScalarAsync(cancellationToken))!;
        if (current > Version)
            throw new InvalidOperationException("The Knowledge database schema is newer than this application.");

        if (current < 1)
        {
            command.CommandText = InitialMigration;
            await command.ExecuteNonQueryAsync(cancellationToken);
            command.CommandText = "INSERT INTO knowledge_schema (version) VALUES (1)";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (current < 2)
        {
            command.CommandText = """
                ALTER TABLE chunk ADD COLUMN last_indexed_at timestamptz NOT NULL DEFAULT now();
                INSERT INTO knowledge_schema (version) VALUES (2);
                """;

            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (current < 3)
        {
            command.CommandText = """
                ALTER TABLE chunk ADD COLUMN document_date date, ADD COLUMN document_owner text;
                CREATE INDEX chunk_doc_type ON chunk (doc_type);
                INSERT INTO knowledge_schema (version) VALUES (3);
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (current < 4)
        {
            command.CommandText = PostgresIndexAliases.Migration;
            await command.ExecuteNonQueryAsync(cancellationToken);
            command.CommandText = "INSERT INTO knowledge_schema (version) VALUES (4)";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (current < 5)
        {
            command.CommandText = LifecycleMigration;
            await command.ExecuteNonQueryAsync(cancellationToken);
            command.CommandText = "INSERT INTO knowledge_schema (version) VALUES (5)";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (current < 6)
        {
            command.CommandText = StructureMigration;
            await command.ExecuteNonQueryAsync(cancellationToken);
            command.CommandText = "INSERT INTO knowledge_schema (version) VALUES (6)";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (current < 7)
        {
            command.CommandText = """
                CREATE TABLE knowledge_chunk_context (
                    document_hash text NOT NULL,
                    chunk_hash text NOT NULL,
                    prompt_version text NOT NULL,
                    context text NOT NULL,
                    PRIMARY KEY (document_hash, chunk_hash, prompt_version)
                );
                DO $migration$
                DECLARE
                    version_number integer;
                    current_table text;
                BEGIN
                    FOR version_number IN
                        SELECT active_version FROM knowledge_index
                        UNION SELECT previous_version FROM knowledge_index WHERE previous_version IS NOT NULL
                    LOOP
                        current_table := format('chunk_v%s', version_number);
                        EXECUTE format('ALTER TABLE %I ADD COLUMN contextual_text text', current_table);
                    END LOOP;
                    SELECT format('chunk_v%s', active_version) INTO current_table FROM knowledge_index;
                    EXECUTE format('CREATE OR REPLACE VIEW chunk AS SELECT * FROM %I', current_table);
                END;
                $migration$;
                INSERT INTO knowledge_schema (version) VALUES (7);
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (current < 8)
        {
            command.CommandText = PostgresVectorMigration.Sql + "INSERT INTO knowledge_schema (version) VALUES (8);";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (current < 9)
        {
            // Previous versions did not read an explicit classification from source metadata.
            command.CommandText = """
                DO $migration$
                DECLARE
                    index_state knowledge_index%ROWTYPE;
                    version_number integer;
                BEGIN
                    SELECT * INTO STRICT index_state FROM knowledge_index FOR UPDATE;
                    FOR version_number IN
                        SELECT index_state.active_version
                        UNION SELECT index_state.previous_version WHERE index_state.previous_version IS NOT NULL
                    LOOP
                        EXECUTE format('UPDATE %I SET acl_groups = %L WHERE acl_groups = %L',
                            format('chunk_v%s', version_number), '{@staff}', '{}');
                    END LOOP;
                    UPDATE knowledge_index SET revision = revision + 1;
                END;
                $migration$;
                INSERT INTO knowledge_schema (version) VALUES (9);
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
