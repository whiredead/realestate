-- One-time: align Projects.OverAllProgress (read by the client space and the public site)
-- with the rule decided on 08/12: a milestone counts once it is finished (Status = 2)
-- AND validated, weighted by WeightPercent. Projects without weighted milestones are untouched.
-- The API keeps the figure in sync from now on (ConstructionProgress.RefreshAsync).
UPDATE p
SET p.OverAllProgress = CAST(ROUND(m.Done * 100.0 / m.Total, 2) AS decimal(5,2))
FROM Projects p
JOIN (
    SELECT ProjectId,
           SUM(WeightPercent) AS Total,
           SUM(CASE WHEN Status = 2 AND IsValidated = 1 THEN WeightPercent ELSE 0 END) AS Done
    FROM ConstructionMilestones
    GROUP BY ProjectId
    HAVING SUM(WeightPercent) > 0
) m ON m.ProjectId = p.Id;
