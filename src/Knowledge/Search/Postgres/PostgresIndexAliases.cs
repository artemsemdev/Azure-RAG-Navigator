using Npgsql;
using RAGNavigator.Knowledge.Interfaces;

namespace RAGNavigator.Knowledge.Search.Postgres;

internal sealed class PostgresIndexAliases(NpgsqlDataSource dataSource) : IIndexAliasManager
{
    internal const string Migration = """
        ALTER TABLE chunk RENAME TO chunk_v1;
        CREATE VIEW chunk AS SELECT * FROM chunk_v1;
        CREATE TABLE knowledge_document_v1 (source_id text PRIMARY KEY, content_hash text NOT NULL);
        CREATE VIEW knowledge_document AS SELECT * FROM knowledge_document_v1;
        CREATE TABLE knowledge_index (
            singleton boolean PRIMARY KEY CHECK (singleton),
            active_version integer NOT NULL,
            previous_version integer,
            next_version integer NOT NULL,
            revision bigint NOT NULL
        );
        INSERT INTO knowledge_index VALUES (true, 1, NULL, 2, 0);
        """ + BuildFunction + """
        CREATE FUNCTION rollback_knowledge_index() RETURNS integer
        LANGUAGE plpgsql SET search_path = public, pg_temp AS $$
        DECLARE
            catalog knowledge_index%ROWTYPE;
        BEGIN
            SELECT * INTO STRICT catalog FROM knowledge_index FOR UPDATE;
            IF catalog.previous_version IS NULL THEN
                RETURN NULL;
            END IF;

            EXECUTE format('CREATE OR REPLACE VIEW chunk AS SELECT * FROM %I', format('chunk_v%s', catalog.previous_version));
            EXECUTE format('CREATE OR REPLACE VIEW knowledge_document AS SELECT * FROM %I',
                format('knowledge_document_v%s', catalog.previous_version));
            UPDATE knowledge_index SET active_version = catalog.previous_version,
                previous_version = catalog.active_version, revision = catalog.revision + 1;
            RETURN catalog.previous_version;
        END;
        $$;
        """;

    internal const string BuildFunction = """
        CREATE OR REPLACE FUNCTION build_knowledge_index() RETURNS integer
        LANGUAGE plpgsql SET search_path = public, pg_temp AS $$
        DECLARE
            catalog knowledge_index%ROWTYPE;
            next_chunks text;
            next_documents text;
            old_chunks text;
            old_documents text;
            copied bigint;
            expected bigint;
            copied_columns text;
        BEGIN
            SELECT * INTO STRICT catalog FROM knowledge_index FOR UPDATE;
            next_chunks := format('chunk_v%s', catalog.next_version);
            next_documents := format('knowledge_document_v%s', catalog.next_version);
            old_chunks := format('chunk_v%s', catalog.active_version);
            old_documents := format('knowledge_document_v%s', catalog.active_version);

            EXECUTE format('CREATE TABLE %I (LIKE %I INCLUDING ALL)', next_chunks, old_chunks);
            EXECUTE format('CREATE TABLE %I (LIKE %I INCLUDING ALL)', next_documents, old_documents);
            SELECT string_agg(quote_ident(attname), ', ' ORDER BY attnum) INTO copied_columns
            FROM pg_attribute WHERE attrelid = to_regclass(old_chunks)
                AND attnum > 0 AND NOT attisdropped AND attgenerated = '';
            EXECUTE format('INSERT INTO %I (%s) SELECT %s FROM chunk', next_chunks, copied_columns, copied_columns);
            GET DIAGNOSTICS copied = ROW_COUNT;
            SELECT count(*) INTO expected FROM chunk;
            IF copied <> expected THEN
                RAISE EXCEPTION 'Staged chunk count differs from the active index';
            END IF;
            EXECUTE format('INSERT INTO %I SELECT * FROM knowledge_document', next_documents);
            GET DIAGNOSTICS copied = ROW_COUNT;
            SELECT count(*) INTO expected FROM knowledge_document;
            IF copied <> expected THEN
                RAISE EXCEPTION 'Staged manifest count differs from the active index';
            END IF;

            EXECUTE format('CREATE OR REPLACE VIEW chunk AS SELECT * FROM %I', next_chunks);
            EXECUTE format('CREATE OR REPLACE VIEW knowledge_document AS SELECT * FROM %I', next_documents);
            IF catalog.previous_version IS NOT NULL THEN
                EXECUTE format('DROP TABLE %I, %I',
                    format('chunk_v%s', catalog.previous_version),
                    format('knowledge_document_v%s', catalog.previous_version));
            END IF;
            UPDATE knowledge_index SET active_version = catalog.next_version,
                previous_version = catalog.active_version, next_version = catalog.next_version + 1,
                revision = catalog.revision + 1;
            RETURN catalog.next_version;
        END;
        $$;
        """;

    public async Task<int> BuildAndSwapAsync(CancellationToken cancellationToken) =>
        (await ChangeAliasAsync(rollback: false, cancellationToken))!.Value;

    public Task<int?> RollbackAsync(CancellationToken cancellationToken) =>
        ChangeAliasAsync(rollback: true, cancellationToken);

    private async Task<int?> ChangeAliasAsync(bool rollback, CancellationToken token)
    {
        await using var connection = await dataSource.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = rollback ? "SELECT rollback_knowledge_index()" : "SELECT build_knowledge_index()";
        var version = await command.ExecuteScalarAsync(token) as int?;
        if (version is not null)
        {
            command.CommandText = rollback
                ? "UPDATE knowledge_index SET active_profile = previous_profile, previous_profile = active_profile"
                : "UPDATE knowledge_index SET previous_profile = active_profile";
            await command.ExecuteNonQueryAsync(token);
        }

        await transaction.CommitAsync(token);
        return version;
    }
}
