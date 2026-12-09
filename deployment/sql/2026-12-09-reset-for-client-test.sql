/*
  2026-12-09: reset the live platform so SAM Group can test it from a clean state.

  Decided on 09/12:
    - Catalogue kept as it is: projects, buildings, floors, units (Zenata as imported
      from "Pricing Zenata 161124 vf.xls": same units, same prices), property types,
      districts, amenities, construction milestones and site updates.
    - Every unit goes back to AVAILABLE, except Zenata: SOLD where the workbook has no
      price (sold or reserved there: 165 of 312), AVAILABLE where it has one.
    - The 3 archived projects are restored.
    - Staff accounts are kept (admin, project admin, sales admin, agents, notary,
      tech lead, technicians) with their project assignments and availabilities.
    - Everything else is deleted: buyers/prospects/test accounts, reservations,
      sales, payments, appointments, notary and final-visit files, handovers,
      warranties, claims, reviews, CRM contacts, notifications, import history,
      audit journal, sessions (everyone signs in again).

  HOW TO RUN (SQL Server, production database):
    1. Take a copy first (Azure portal > database > Copy), so it can be undone.
    2. Run as is: @Apply = 0 only SHOWS what would change, then rolls back.
    3. Read the grids. If right, set @Apply = 1 and run again.
  Safety: foreign keys are switched off during the run and checked again at the end;
  if any row would be left pointing at deleted data, the whole run is rolled back.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 0;   -- 0 = preview only, 1 = apply

BEGIN TRANSACTION;

/* ---------- What is kept / deleted: accounts ---------- */
IF OBJECT_ID('tempdb..#StaffRoles') IS NOT NULL DROP TABLE #StaffRoles;
SELECT Name INTO #StaffRoles FROM (VALUES
    ('GLOBAL_ADMIN'), ('PROJECT_ADMIN'), ('SALES_ADMIN'), ('SALES_AGENT'),
    ('NOTARY'), ('TECH_LEAD'), ('TECHNICIAN')) v(Name);

IF OBJECT_ID('tempdb..#DelUsers') IS NOT NULL DROP TABLE #DelUsers;
SELECT u.Id INTO #DelUsers
FROM AspNetUsers u
WHERE NOT EXISTS (SELECT 1 FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId
                  WHERE ur.UserId = u.Id AND r.Name IN (SELECT Name FROM #StaffRoles));

SELECT 'Accounts KEPT' AS [Step], u.Email, u.FirstName, u.LastName,
       STRING_AGG(r.Name, ', ') AS Roles
FROM AspNetUsers u
JOIN AspNetUserRoles ur ON ur.UserId = u.Id JOIN AspNetRoles r ON r.Id = ur.RoleId
WHERE u.Id NOT IN (SELECT Id FROM #DelUsers)
GROUP BY u.Email, u.FirstName, u.LastName
ORDER BY Roles, u.Email;

SELECT 'Accounts DELETED' AS [Step], u.Email, u.FirstName, u.LastName,
       (SELECT STRING_AGG(r.Name, ', ') FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId
        WHERE ur.UserId = u.Id) AS Roles
FROM AspNetUsers u WHERE u.Id IN (SELECT Id FROM #DelUsers)
ORDER BY u.Email;

/* ---------- Units and projects before ---------- */
-- A unit belongs to its project through its floor and building.
SELECT 'Units BEFORE' AS [Step], p.Name AS Project, u.Status, COUNT(*) AS Units
FROM Units u JOIN Floors f ON f.Id = u.FloorId JOIN Immeubles i ON i.Id = f.ImmeubleId JOIN Projects p ON p.Id = i.ProjectId
GROUP BY p.Name, u.Status ORDER BY p.Name, u.Status;

/* ---------- Switch off the enabled foreign keys (only those) ---------- */
IF OBJECT_ID('tempdb..#Fks') IS NOT NULL DROP TABLE #Fks;
SELECT QUOTENAME(s.name) + '.' + QUOTENAME(t.name) AS TableName, QUOTENAME(fk.name) AS FkName
INTO #Fks
FROM sys.foreign_keys fk
JOIN sys.tables t ON t.object_id = fk.parent_object_id
JOIN sys.schemas s ON s.schema_id = t.schema_id
WHERE fk.is_disabled = 0;

DECLARE @sql nvarchar(max) = N'';
SELECT @sql += N'ALTER TABLE ' + TableName + N' NOCHECK CONSTRAINT ' + FkName + N';' + CHAR(10) FROM #Fks;
EXEC sp_executesql @sql;

/* ---------- Activity data: emptied ---------- */
IF OBJECT_ID('tempdb..#Wipe') IS NOT NULL DROP TABLE #Wipe;
CREATE TABLE #Wipe (Name sysname PRIMARY KEY, RowsBefore int NULL);
INSERT INTO #Wipe (Name) VALUES
  -- Sales cycle
  ('Reservations'), ('ReservationBuyers'), ('ReservationDocuments'),
  ('Sales'), ('Purchases'),
  ('PaymentSchedules'), ('PaymentInstallments'), ('Payments'), ('PaymentAllocations'),
  ('PaymentProofs'), ('PaymentTracking'),
  -- Visits and appointments
  ('Appointments'), ('AppointmentReviews'), ('AppointmentAssignmentHistories'),
  ('AppointmentVisitReports'), ('Leads'), ('PerformanceIndicators'),
  -- Notary
  ('NotaryAppointments'), ('NotaryAppointmentAssignmentHistories'),
  ('NotaryBlocks'), ('NotaryDateDisponibilite'),
  -- Agents' one-off unavailabilities (weekly hours are kept)
  ('AgentBlocks'), ('AgentDateOverrides'),
  -- Final visit, handover, warranty, title
  ('FinalVisitCases'), ('FinalVisitAppointments'), ('FinalVisitReports'),
  ('FinalVisitDocuments'), ('Snags'), ('SnagHistories'),
  ('HandoverAppointments'), ('HandoverReports'), ('HandoverItems'),
  ('Warranties'), ('PropertyDeliveries'),
  ('UnitTitleStates'), ('UnitTitleHistories'), ('UnitStatusHistories'),
  -- After-sales and reviews
  ('AfterSaleClaims'), ('ClaimAttachments'), ('ClaimComments'), ('ClaimHistory'),
  ('Feedbacks'), ('Incidents'),
  -- Contacts, invitations, favourites
  ('CrmContacts'), ('AccountInvitations'),
  ('InternalInvitations'), ('InternalInvitationProjectAssignments'),
  ('LikedProjects'),
  -- Technical history
  ('Notifications'), ('SentReminders'), ('IdempotencyKeys'),
  ('ImportBatches'), ('ImportRows'),
  ('AuditLogs'), ('AuditLogSubjects'),
  ('SessionRefreshTokens');

-- Only tables that exist in this database
DELETE FROM #Wipe WHERE OBJECT_ID(QUOTENAME(Name)) IS NULL;

DECLARE @name sysname, @count int;
DECLARE wipe CURSOR LOCAL FAST_FORWARD FOR SELECT Name FROM #Wipe;
OPEN wipe;
FETCH NEXT FROM wipe INTO @name;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'SELECT @c = COUNT(*) FROM ' + QUOTENAME(@name) + N'; DELETE FROM ' + QUOTENAME(@name) + N';';
    EXEC sp_executesql @sql, N'@c int OUTPUT', @c = @count OUTPUT;
    UPDATE #Wipe SET RowsBefore = @count WHERE Name = @name;
    FETCH NEXT FROM wipe INTO @name;
END
CLOSE wipe; DEALLOCATE wipe;

SELECT 'Tables emptied' AS [Step], Name AS [Table], RowsBefore AS RowsDeleted
FROM #Wipe ORDER BY RowsBefore DESC, Name;

/* ---------- Non-staff accounts: their links, then the accounts ---------- */
-- Every table pointing at AspNetUsers, except the catalogue: a project, building or
-- unit pointing at a deleted account makes the final check fail (nothing changes).
DECLARE @links nvarchar(max) = N'';
SELECT @links += N'DELETE FROM ' + QUOTENAME(s.name) + N'.' + QUOTENAME(t.name)
               + N' WHERE ' + QUOTENAME(c.name) + N' IN (SELECT Id FROM #DelUsers);' + CHAR(10)
FROM sys.foreign_key_columns fkc
JOIN sys.tables t  ON t.object_id = fkc.parent_object_id
JOIN sys.schemas s ON s.schema_id = t.schema_id
JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
WHERE fkc.referenced_object_id = OBJECT_ID('AspNetUsers')
  AND t.name NOT IN ('AspNetUsers', 'Projects', 'Immeubles', 'Floors', 'Units', 'TypeBiens', 'Quartiers',
                     'ConstructionMilestones', 'ConstructionUpdates');
EXEC sp_executesql @links;

DELETE FROM AspNetUsers WHERE Id IN (SELECT Id FROM #DelUsers);
PRINT CONCAT('Accounts deleted: ', @@ROWCOUNT);

/* ---------- Catalogue reset ---------- */
UPDATE Units SET Status = 'AVAILABLE' WHERE Status <> 'AVAILABLE';
PRINT CONCAT('Units back to AVAILABLE: ', @@ROWCOUNT);

/* Zenata: same as "Pricing Zenata 161124 vf.xls". The workbook leaves the price
   empty on a sold or reserved unit (its summary: 312 units, 165 sold, 147 to sell).
   The import created every unit AVAILABLE; here a unit without any price is SOLD. */
UPDATE u SET Status = CASE WHEN u.LatestPrice IS NULL AND u.PriceSaleableValue IS NULL AND u.PriceSaleableValue1 IS NULL
                           THEN 'SOLD' ELSE 'AVAILABLE' END
FROM Units u JOIN Floors f ON f.Id = u.FloorId JOIN Immeubles i ON i.Id = f.ImmeubleId JOIN Projects p ON p.Id = i.ProjectId
WHERE p.Name LIKE '%Zenata%';
PRINT CONCAT('Zenata units set from the workbook: ', @@ROWCOUNT);

-- Compare with the workbook's "Synthèse immeubles" sheet
SELECT 'Zenata vs workbook' AS [Step], w.Building,
       w.Units AS WorkbookUnits, COUNT(u.Id) AS AppUnits,
       w.Sold AS WorkbookSold, SUM(CASE WHEN u.Status = 'SOLD' THEN 1 ELSE 0 END) AS AppSold,
       w.ToSell AS WorkbookToSell, SUM(CASE WHEN u.Status = 'AVAILABLE' THEN 1 ELSE 0 END) AS AppToSell,
       SUM(u.LatestPrice) AS AppPriceToSell
FROM (VALUES ('Camélia', 20, 14, 6), ('Iris', 41, 23, 18), ('Pivoine', 44, 19, 25), ('Oranger', 21, 4, 17),
             ('Flora', 21, 7, 14), ('Hortensia', 20, 9, 11), ('Orchidée', 66, 47, 19), ('Acacia', 44, 34, 10),
             ('Dahlia', 20, 5, 15), ('Lilas', 15, 3, 12)) w(Building, Units, Sold, ToSell)
LEFT JOIN Immeubles i ON i.Name COLLATE Latin1_General_CI_AI LIKE '%' + w.Building + '%' COLLATE Latin1_General_CI_AI
LEFT JOIN Projects p ON p.Id = i.ProjectId AND p.Name LIKE '%Zenata%'
LEFT JOIN Floors f ON f.ImmeubleId = i.Id AND p.Id IS NOT NULL
LEFT JOIN Units u ON u.FloorId = f.Id
GROUP BY w.Building, w.Units, w.Sold, w.ToSell
ORDER BY w.Building;

UPDATE Projects SET IsArchived = 0, ArchivedAt = NULL, ArchivedBy = NULL, ArchiveReason = NULL
WHERE IsArchived = 1;
PRINT CONCAT('Projects restored: ', @@ROWCOUNT);

UPDATE Projects SET NumberLikes = 0 WHERE NumberLikes <> 0;   -- favourites were deleted

SELECT 'Units AFTER' AS [Step], p.Name AS Project, u.Status, COUNT(*) AS Units,
       SUM(CASE WHEN u.LatestPrice IS NULL THEN 1 ELSE 0 END) AS WithoutPrice
FROM Units u JOIN Floors f ON f.Id = u.FloorId JOIN Immeubles i ON i.Id = f.ImmeubleId JOIN Projects p ON p.Id = i.ProjectId
GROUP BY p.Name, u.Status ORDER BY p.Name, u.Status;

SELECT 'Projects AFTER' AS [Step], p.Name, p.IsArchived, p.StatusGlobal, p.OverAllProgress,
       (SELECT COUNT(*) FROM Units u JOIN Floors f ON f.Id = u.FloorId JOIN Immeubles i ON i.Id = f.ImmeubleId
        WHERE i.ProjectId = p.Id) AS Units
FROM Projects p ORDER BY p.Name;

/* ---------- Foreign keys back on, every row checked ---------- */
SET @sql = N'';
SELECT @sql += N'ALTER TABLE ' + TableName + N' WITH CHECK CHECK CONSTRAINT ' + FkName + N';' + CHAR(10) FROM #Fks;
EXEC sp_executesql @sql;   -- any leftover link fails here and rolls everything back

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
