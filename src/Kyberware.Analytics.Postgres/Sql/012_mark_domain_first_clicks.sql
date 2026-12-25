-- Marks each domain with the hour of its first click. Parameters: @from, @to (hour-aligned, half open).
--
-- DomainRepository.TakeHostOfUnverifiedDomainAsync reads the mark. It says that visitors used the domain,
-- also when the click events and the rollups are deleted. The click of a crawler counts too, because the
-- domain served the link.
--
-- The rollup rows are the source, not click_events: the pass that calls this has just written them, and a
-- rollup of an earlier release is still there when its click events are gone. The first mark stays. A rollup
-- row names its link, but not its domain, so the clicks of a deleted link set no mark.

UPDATE domains AS d
SET first_click_at = served.first_click_at
FROM (
    SELECT l.domain_id,
           min(h.bucket) AS first_click_at
    FROM click_rollup_hourly AS h
    JOIN links AS l ON l.id = h.link_id
    WHERE h.bucket >= @from
      AND h.bucket <  @to
    GROUP BY l.domain_id
) AS served
WHERE d.id = served.domain_id
  AND d.first_click_at IS NULL;
