-- 0009: operational indicators for a period [p_from, p_to).
-- Records are counted by the date they were opened. Rates are NULL when there is nothing to measure.

CREATE FUNCTION operational_indicators(p_from timestamptz, p_to timestamptz)
RETURNS TABLE (
    incidents_opened      bigint,
    incidents_resolved    bigint,
    resolved_within_sla   bigint,
    sla_compliance_pct    numeric,
    open_breached         bigint,
    changes_opened        bigint,
    changes_completed     bigint,
    changes_failed        bigint,
    changes_rejected      bigint,
    change_success_pct    numeric)
LANGUAGE sql STABLE AS $$
    WITH inc AS (
        SELECT count(*) AS opened,
               count(*) FILTER (WHERE i.status IN ('RESOLVED', 'CLOSED')) AS resolved,
               count(*) FILTER (WHERE i.status IN ('RESOLVED', 'CLOSED') AND s.resolution_state = 'MET') AS met,
               count(*) FILTER (WHERE i.status NOT IN ('RESOLVED', 'CLOSED') AND s.resolution_state = 'BREACHED')
                   AS open_breached
        FROM incidents i
        JOIN incident_sla s ON s.incident_id = i.id
        WHERE i.created_at >= p_from AND i.created_at < p_to
    ), chg AS (
        SELECT count(*) AS opened,
               count(*) FILTER (WHERE status = 'COMPLETED') AS completed,
               count(*) FILTER (WHERE status = 'FAILED') AS failed,
               count(*) FILTER (WHERE status = 'REJECTED') AS rejected
        FROM change_requests
        WHERE created_at >= p_from AND created_at < p_to
    )
    SELECT inc.opened, inc.resolved, inc.met,
           round(100.0 * inc.met / NULLIF(inc.resolved, 0), 1),
           inc.open_breached,
           chg.opened, chg.completed, chg.failed, chg.rejected,
           round(100.0 * chg.completed / NULLIF(chg.completed + chg.failed, 0), 1)
    FROM inc CROSS JOIN chg
$$;
