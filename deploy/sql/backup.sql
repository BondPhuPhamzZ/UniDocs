BACKUP DATABASE UniDocs TO DISK = N'/var/opt/mssql/data/UniDocs.bak' WITH INIT, FORMAT, CHECKSUM;
GO
RESTORE VERIFYONLY FROM DISK = N'/var/opt/mssql/data/UniDocs.bak' WITH CHECKSUM;
GO
