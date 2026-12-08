/*
  2026-12-08 review: test data on the live site and duplicate property types.

    - "test test" and "E2E Workflow" records
    - two "Studio" and two "Appartement 2 Chambres" property types (TypeBiens)

  HOW TO RUN (SQL Server, against the production database):
    1. Run it as is. @Apply = 0: it only SHOWS what it would change, then rolls back.
    2. Read the result grids. If they hold only test rows and the expected duplicates,
       set @Apply = 1 and run it again. Everything happens in one transaction.

  What it does, following the application's own rules:
    - Duplicate property types: for each group with the same name, the type used by the
      most units is kept (lowest Id on a tie). Units, building links, project links and
      appointment requests are moved onto it, then the duplicates are deleted.
    - Test accounts: deactivated, as the app's "Delete user" does (locked out, never
      removed, so history stays consistent). Global admins are never touched.
    - Test contacts (CRM): archived, as the app does.
    - Test projects: archived, as the app does (hidden from the public site, read-only).
    Buildings and districts that match are only listed: remove them in the admin screens.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 0;   -- 0 = preview only, 1 = apply

DECLARE @Now datetime2 = SYSUTCDATETIME();

-- A record is "test" when its name is exactly "test test" or it mentions E2E.
-- ---------------------------------------------------------------------------
BEGIN TRANSACTION;

/* ---------- 1. Duplicate property types ---------- */
IF OBJECT_ID('tempdb..#TypeMap') IS NOT NULL DROP TABLE #TypeMap;

WITH Types AS (
    SELECT t.Id,
           t.Name,
           NameKey = LOWER(LTRIM(RTRIM(t.Name))),
           UnitCount = (SELECT COUNT(*) FROM Units u WHERE u.TypeBienId = t.Id)
    FROM TypeBiens t
    WHERE t.Name IS NOT NULL
),
Ranked AS (
    SELECT *,
           KeepId = FIRST_VALUE(Id) OVER (PARTITION BY NameKey ORDER BY UnitCount DESC, Id),
           GroupSize = COUNT(*) OVER (PARTITION BY NameKey)
    FROM Types
)
SELECT DuplicateId = Id, KeepId, Name, UnitCount
INTO #TypeMap
FROM Ranked
WHERE GroupSize > 1 AND Id <> KeepId;

SELECT 'Property types to merge' AS [Step], m.Name, m.DuplicateId, m.UnitCount AS DuplicateUnits,
       m.KeepId, k.Price AS KeepPrice, d.Price AS DuplicatePrice,
       k.NbrChambre AS KeepRooms, d.NbrChambre AS DuplicateRooms
FROM #TypeMap m
JOIN TypeBiens k ON k.Id = m.KeepId
JOIN TypeBiens d ON d.Id = m.DuplicateId;

-- Units
UPDATE u SET TypeBienId = m.KeepId
FROM Units u JOIN #TypeMap m ON u.TypeBienId = m.DuplicateId;
PRINT CONCAT('Units moved to the kept type: ', @@ROWCOUNT);

-- Building links: drop the ones the kept type already has, move the others
DELETE l FROM ImmeubleTypeBien l
JOIN #TypeMap m ON l.TypeBienId = m.DuplicateId
WHERE EXISTS (SELECT 1 FROM ImmeubleTypeBien k WHERE k.TypeBienId = m.KeepId AND k.ImmeubleId = l.ImmeubleId);
UPDATE l SET TypeBienId = m.KeepId
FROM ImmeubleTypeBien l JOIN #TypeMap m ON l.TypeBienId = m.DuplicateId;
PRINT CONCAT('Building links moved: ', @@ROWCOUNT);

-- Project links: same
DELETE l FROM ProjectTypeBiens l
JOIN #TypeMap m ON l.TypeBienId = m.DuplicateId
WHERE EXISTS (SELECT 1 FROM ProjectTypeBiens k WHERE k.TypeBienId = m.KeepId AND k.ProjectId = l.ProjectId);
UPDATE l SET TypeBienId = m.KeepId
FROM ProjectTypeBiens l JOIN #TypeMap m ON l.TypeBienId = m.DuplicateId;
PRINT CONCAT('Project links moved: ', @@ROWCOUNT);

-- Appointment requests keep their types as a comma list ("3,7,12")
DECLARE @Changed int = 1;
WHILE @Changed > 0
BEGIN
    UPDATE a
    SET TypeBienIds = SUBSTRING(x.Replaced, 2, LEN(x.Replaced) - 2)
    FROM Appointments a
    JOIN #TypeMap m ON CHARINDEX(CONCAT(',', m.DuplicateId, ','), CONCAT(',', a.TypeBienIds, ',')) > 0
    CROSS APPLY (SELECT Replaced = REPLACE(CONCAT(',', a.TypeBienIds, ','),
                                           CONCAT(',', m.DuplicateId, ','),
                                           CONCAT(',', m.KeepId, ','))) x;
    SET @Changed = @@ROWCOUNT;
END

DELETE t FROM TypeBiens t JOIN #TypeMap m ON t.Id = m.DuplicateId;
PRINT CONCAT('Duplicate property types deleted: ', @@ROWCOUNT);

/* ---------- 2. Test accounts: deactivate ---------- */
SELECT 'Accounts to deactivate' AS [Step], u.Id, u.UserName, u.Email, u.FirstName, u.LastName, u.LockoutEnd
FROM AspNetUsers u
WHERE ((LTRIM(RTRIM(u.FirstName)) = 'test' AND LTRIM(RTRIM(u.LastName)) = 'test')
       OR CONCAT(u.FirstName, ' ', u.LastName, ' ', u.UserName, ' ', u.Email) LIKE '%E2E%')
  AND NOT EXISTS (SELECT 1 FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId
                  WHERE ur.UserId = u.Id AND r.Name = 'GLOBAL_ADMIN');

UPDATE u SET LockoutEnabled = 1, LockoutEnd = '9999-12-31T23:59:59.9999999+00:00',
             SecurityStamp = CONVERT(nvarchar(36), NEWID())
FROM AspNetUsers u
WHERE ((LTRIM(RTRIM(u.FirstName)) = 'test' AND LTRIM(RTRIM(u.LastName)) = 'test')
       OR CONCAT(u.FirstName, ' ', u.LastName, ' ', u.UserName, ' ', u.Email) LIKE '%E2E%')
  AND NOT EXISTS (SELECT 1 FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId
                  WHERE ur.UserId = u.Id AND r.Name = 'GLOBAL_ADMIN');
PRINT CONCAT('Test accounts deactivated: ', @@ROWCOUNT);

-- Their sessions end now
DELETE s FROM SessionRefreshTokens s
JOIN AspNetUsers u ON u.Id = s.UserId
WHERE u.LockoutEnd = '9999-12-31T23:59:59.9999999+00:00'
  AND ((LTRIM(RTRIM(u.FirstName)) = 'test' AND LTRIM(RTRIM(u.LastName)) = 'test')
       OR CONCAT(u.FirstName, ' ', u.LastName, ' ', u.UserName, ' ', u.Email) LIKE '%E2E%');

/* ---------- 3. Test contacts: archive ---------- */
SELECT 'Contacts to archive' AS [Step], c.Id, c.FirstName, c.LastName, c.Email, c.Phone, c.ArchivedAt
FROM CrmContacts c
WHERE c.ArchivedAt IS NULL
  AND ((LTRIM(RTRIM(c.FirstName)) = 'test' AND LTRIM(RTRIM(c.LastName)) = 'test')
       OR CONCAT(c.FirstName, ' ', c.LastName, ' ', c.Email) LIKE '%E2E%');

UPDATE c SET ArchivedAt = @Now, UpdatedAt = @Now
FROM CrmContacts c
WHERE c.ArchivedAt IS NULL
  AND ((LTRIM(RTRIM(c.FirstName)) = 'test' AND LTRIM(RTRIM(c.LastName)) = 'test')
       OR CONCAT(c.FirstName, ' ', c.LastName, ' ', c.Email) LIKE '%E2E%');
PRINT CONCAT('Test contacts archived: ', @@ROWCOUNT);

/* ---------- 4. Test projects: archive ---------- */
SELECT 'Projects to archive' AS [Step], p.Id, p.Name, p.IsArchived, p.StatusGlobal
FROM Projects p
WHERE p.IsArchived = 0 AND (p.Name LIKE '%E2E%' OR LTRIM(RTRIM(p.Name)) IN ('test', 'test test'));

UPDATE p SET IsArchived = 1, ArchivedAt = @Now, ArchiveReason = 'Données de test (revue du 08/12/2026)'
FROM Projects p
WHERE p.IsArchived = 0 AND (p.Name LIKE '%E2E%' OR LTRIM(RTRIM(p.Name)) IN ('test', 'test test'));
PRINT CONCAT('Test projects archived: ', @@ROWCOUNT);

/* ---------- 5. Listed only ---------- */
SELECT 'Building (remove in admin if test)' AS [Step], i.Id, i.Name FROM Immeubles i
WHERE i.Name LIKE '%E2E%' OR LTRIM(RTRIM(i.Name)) IN ('test', 'test test');
SELECT 'District (remove in admin if test)' AS [Step], q.Id, q.Name FROM Quartiers q
WHERE q.Name LIKE '%E2E%' OR LTRIM(RTRIM(q.Name)) IN ('test', 'test test');

IF @Apply = 1
BEGIN
    COMMIT TRANSACTION;
    PRINT 'APPLIED.';
END
ELSE
BEGIN
    ROLLBACK TRANSACTION;
    PRINT 'PREVIEW ONLY: nothing was changed. Set @Apply = 1 to apply.';
END
