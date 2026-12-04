-- Inventory helper for the explicitly authorized local AI-SQG disposable DEV database.
-- Inventory only. This does not install schema, validate trigger behavior or prove authorization.
-- A human must independently verify the approved DEV server fingerprint and one-use DB first.
BEGIN READ ONLY;
DO $$
BEGIN
    IF current_database() !~ '^ai_sqg_m0_dev_[a-z0-9_]+$' THEN
        RAISE EXCEPTION 'Refusing inventory outside an explicitly named AI-SQG disposable DEV database';
    END IF;
END;
$$;
SELECT current_database() AS database_name, current_user AS execution_role,
       current_setting('server_version') AS server_version,
       current_setting('transaction_read_only') AS transaction_read_only;
WITH target AS (
    SELECT c.oid, n.nspname, c.relname, c.relrowsecurity
    FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
    WHERE n.nspname IN ('catalog','design','reviews','governance') AND c.relkind='r'
)
SELECT 'tables' AS inventory, count(*) AS observed, 44 AS expected_from_draft FROM target
UNION ALL
SELECT 'foreign_keys', count(*), 115 FROM pg_catalog.pg_constraint k
    WHERE k.contype='f' AND k.conrelid IN (SELECT oid FROM target)
UNION ALL
SELECT 'user_triggers', count(*), 41 FROM pg_catalog.pg_trigger t
    WHERE NOT t.tgisinternal AND t.tgrelid IN (SELECT oid FROM target)
UNION ALL
SELECT 'row_security_enabled_tables', count(*), NULL::bigint FROM target WHERE relrowsecurity;
SELECT n.nspname AS schema_name, c.relname AS table_name, t.tgname AS trigger_name,
       t.tgenabled, t.tgdeferrable, t.tginitdeferred
FROM pg_catalog.pg_trigger t JOIN pg_catalog.pg_class c ON c.oid=t.tgrelid
JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
WHERE n.nspname IN ('catalog','design','reviews','governance') AND NOT t.tgisinternal
ORDER BY 1,2,3;
ROLLBACK;
