-- Run after backing up the target database.
-- sqlcmd -S localhost -E -C -b -f 65001 -d <target> -v ExpectedDatabase="<target>" -i Phase10B2-Republish-JavaScript.sql
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME()<>N'$(ExpectedDatabase)' OR DB_NAME() IN (N'master',N'model',N'msdb',N'tempdb')
    THROW 51000,'Wrong target database.',1;

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT 1 FROM dbo.Skills s WITH(UPDLOCK,HOLDLOCK)
    JOIN dbo.SubCategories sc ON sc.Id=s.SubCategoryId AND sc.Slug=N'web-development' AND sc.IsActive=1
    JOIN dbo.Categories c ON c.Id=sc.CategoryId AND c.Slug=N'technology' AND c.IsActive=1
    WHERE s.Id=2 AND s.Slug=N'javascript' AND s.NameEn=N'JavaScript'
        AND s.Level=0 AND s.AccessTier=0 AND s.Status IN (1,2)
        AND LTRIM(RTRIM(s.Description))<>N'')
    THROW 51001,'The original JavaScript record does not match the approved publication conditions.',1;

UPDATE dbo.Skills SET Status=1 WHERE Id=2 AND Status=2;
DECLARE @Published int=@@ROWCOUNT;
COMMIT;
SELECT @Published AS JavaScriptRowsRepublished;
