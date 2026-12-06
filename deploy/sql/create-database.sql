-- Creates the database and an account that can change only this database. Safe to run again, also after a restore.
IF DB_ID(N'UniDocs') IS NULL CREATE DATABASE UniDocs;
GO
-- The same setting EF Core uses for databases it creates.
IF EXISTS (SELECT 1 FROM sys.databases WHERE name = N'UniDocs' AND is_read_committed_snapshot_on = 0)
    ALTER DATABASE UniDocs SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;
GO
IF SUSER_ID(N'unidocs') IS NULL
    CREATE LOGIN unidocs WITH PASSWORD = N'$(SQL_APP_SECRET)', DEFAULT_DATABASE = UniDocs;
GO
USE UniDocs;
GO
IF USER_ID(N'unidocs') IS NULL CREATE USER unidocs FOR LOGIN unidocs;
ELSE ALTER USER unidocs WITH LOGIN = unidocs;
ALTER ROLE db_owner ADD MEMBER unidocs;
GO
