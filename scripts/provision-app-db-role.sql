-- Creates or repairs the least-privilege role that BlazorShop.API uses, and hands it the tables.
-- Run it through provision-app-db-role.sh, which sets app_user and app_password. Safe to repeat.
-- It runs as the bootstrap superuser, in one transaction: any failure changes nothing.
\set ON_ERROR_STOP on
\set VERBOSITY terse

-- Keep the password out of the server log, also when a statement fails.
SET log_statement = 'none';
SET log_min_duration_statement = -1;
SET log_min_error_statement = 'panic';
SET password_encryption = 'scram-sha-256';
-- The application role can create objects in public, so a superuser must not resolve names there.
SET search_path = pg_catalog;

BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '60s';
SELECT set_config('blazorshop.app_user', :'app_user', true) AS app_user_setting \gset

DO $check$
DECLARE app_user text := current_setting('blazorshop.app_user');
BEGIN
    IF NOT (SELECT rolsuper FROM pg_roles WHERE rolname = current_user) THEN
        RAISE EXCEPTION 'run this as the bootstrap superuser';
    END IF;
    IF EXISTS (SELECT FROM pg_roles WHERE rolname = app_user AND rolsuper) THEN
        RAISE EXCEPTION 'role % is a superuser; choose another application role', app_user;
    END IF;
END
$check$;

SELECT format('CREATE ROLE %I', :'app_user')
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'app_user') \gexec
ALTER ROLE :"app_user" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD :'app_password';

GRANT CONNECT, TEMPORARY ON DATABASE :"DBNAME" TO :"app_user";
GRANT USAGE, CREATE ON SCHEMA public TO :"app_user";

-- Tables only. Identity sequences and indexes follow their table; the schema and the database do not move.
SELECT format('ALTER TABLE public.%I OWNER TO %I', c.relname, :'app_user')
FROM pg_class c
WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'p')
    AND pg_get_userbyid(c.relowner) <> :'app_user'
ORDER BY c.relname \gexec

DO $verify$
DECLARE app_user text := current_setting('blazorshop.app_user');
BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = app_user AND rolcanlogin AND NOT rolsuper
        AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolreplication AND NOT rolbypassrls) THEN
        RAISE EXCEPTION 'role % has unexpected attributes', app_user;
    END IF;
    IF EXISTS (SELECT FROM pg_auth_members WHERE member = app_user::regrole) THEN
        RAISE EXCEPTION 'role % is a member of another role; revoke that first', app_user;
    END IF;
    IF EXISTS (SELECT FROM pg_database WHERE datdba = app_user::regrole)
        OR EXISTS (SELECT FROM pg_namespace WHERE nspowner = app_user::regrole AND nspname = 'public') THEN
        RAISE EXCEPTION 'role % must not own a database or schema public', app_user;
    END IF;
    IF EXISTS (SELECT FROM pg_class WHERE relnamespace = 'public'::regnamespace
        AND relkind IN ('r', 'p', 'S') AND relowner <> app_user::regrole) THEN
        RAISE EXCEPTION 'schema public still has a table or sequence that role % does not own', app_user;
    END IF;
END
$verify$;
COMMIT;

SELECT format('OK role=%s rolsuper=%s rolcreatedb=%s rolcreaterole=%s rolreplication=%s rolbypassrls=%s tables_owned=%s tables_left=%s',
    r.rolname, r.rolsuper, r.rolcreatedb, r.rolcreaterole, r.rolreplication, r.rolbypassrls,
    count(c.oid) FILTER (WHERE c.relowner = r.oid), count(c.oid) FILTER (WHERE c.relowner <> r.oid))
FROM pg_roles r
LEFT JOIN pg_class c ON c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'p')
WHERE r.rolname = :'app_user'
GROUP BY r.rolname, r.rolsuper, r.rolcreatedb, r.rolcreaterole, r.rolreplication, r.rolbypassrls;
