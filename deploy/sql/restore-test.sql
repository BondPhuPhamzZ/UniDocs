-- Restores UniDocs.bak next to the live database, checks it, compares row counts and removes the copy.
RESTORE DATABASE UniDocsRestoreTest FROM DISK = N'/var/opt/mssql/data/UniDocs.bak'
    WITH CHECKSUM, MOVE N'UniDocs' TO N'/var/opt/mssql/data/UniDocsRestoreTest.mdf',
    MOVE N'UniDocs_log' TO N'/var/opt/mssql/data/UniDocsRestoreTest.ldf';
GO
DBCC CHECKDB (UniDocsRestoreTest) WITH NO_INFOMSGS;
GO
SELECT 'live' AS Source,
    (SELECT COUNT(*) FROM UniDocs.dbo.Users) AS Users, (SELECT COUNT(*) FROM UniDocs.dbo.Documents) AS Documents,
    (SELECT COUNT(*) FROM UniDocs.dbo.VnPayOrders) AS Orders
UNION ALL
SELECT 'restored',
    (SELECT COUNT(*) FROM UniDocsRestoreTest.dbo.Users), (SELECT COUNT(*) FROM UniDocsRestoreTest.dbo.Documents),
    (SELECT COUNT(*) FROM UniDocsRestoreTest.dbo.VnPayOrders);
GO
DROP DATABASE UniDocsRestoreTest;
GO
