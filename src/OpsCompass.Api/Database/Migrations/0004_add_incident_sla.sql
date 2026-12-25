-- 0004: SLA for incidents.
-- Targets per priority live in sla_policies. Two clocks run per incident:
--   response   : from creation until the first response (the incident leaves NEW). Never paused.
--   resolution : from creation until RESOLVED. It stops while the incident is PENDING (waiting for the
--                user) and while it is RESOLVED (so a reopened incident does not pay for that time).
-- Times are calendar time (24x7). The states are calculated by pure functions and exposed by the view
-- incident_sla: ON_TRACK, AT_RISK (75% or more of the target used), BREACHED, PAUSED and MET.

ALTER TABLE incidents
    ADD COLUMN first_response_at timestamptz,
    ADD COLUMN pending_since     timestamptz,
    ADD COLUMN paused_seconds    bigint NOT NULL DEFAULT 0;

-- Incidents that already exist get the best values we can infer. The incident trigger is switched off
-- only for this backfill (closed incidents cannot be updated otherwise).
ALTER TABLE incidents DISABLE TRIGGER trg_incidents_enforce_rules;
UPDATE incidents SET first_response_at = COALESCE(resolved_at, updated_at) WHERE status <> 'NEW';
UPDATE incidents SET pending_since = updated_at WHERE status = 'PENDING';
ALTER TABLE incidents ENABLE TRIGGER trg_incidents_enforce_rules;

ALTER TABLE incidents
    ADD CONSTRAINT ck_incidents_pending_since CHECK ((status = 'PENDING') = (pending_since IS NOT NULL)),
    ADD CONSTRAINT ck_incidents_paused_seconds CHECK (paused_seconds >= 0);

CREATE TABLE sla_policies (
    priority           smallint PRIMARY KEY,
    response_minutes   integer  NOT NULL,
    resolution_minutes integer  NOT NULL,
    CONSTRAINT ck_sla_policies_priority CHECK (priority BETWEEN 1 AND 4),
    CONSTRAINT ck_sla_policies_response CHECK (response_minutes > 0),
    CONSTRAINT ck_sla_policies_resolution CHECK (resolution_minutes >= response_minutes)
);

INSERT INTO sla_policies (priority, response_minutes, resolution_minutes) VALUES
    (1,   15,  240),
    (2,   30,  480),
    (3,  240, 1440),
    (4,  480, 4320);

CREATE FUNCTION sla_response_state(
    p_created_at timestamptz, p_responded_at timestamptz, p_target_minutes integer, p_now timestamptz)
RETURNS text
LANGUAGE plpgsql STABLE AS $$
DECLARE
    v_due timestamptz := p_created_at + make_interval(mins => p_target_minutes);
BEGIN
    IF p_responded_at IS NOT NULL THEN
        RETURN CASE WHEN p_responded_at <= v_due THEN 'MET' ELSE 'BREACHED' END;
    END IF;
    IF p_now > v_due THEN
        RETURN 'BREACHED';
    END IF;
    IF p_now >= p_created_at + (v_due - p_created_at) * 0.75 THEN
        RETURN 'AT_RISK';
    END IF;
    RETURN 'ON_TRACK';
END;
$$;

CREATE FUNCTION sla_resolution_state(
    p_status text, p_created_at timestamptz, p_resolved_at timestamptz, p_paused_seconds bigint,
    p_pending_since timestamptz, p_target_minutes integer, p_now timestamptz)
RETURNS text
LANGUAGE plpgsql STABLE AS $$
DECLARE
    v_target interval := make_interval(mins => p_target_minutes);
    v_active interval;
BEGIN
    IF p_status IN ('RESOLVED', 'CLOSED') THEN
        v_active := (p_resolved_at - p_created_at) - make_interval(secs => p_paused_seconds::double precision);
        RETURN CASE WHEN v_active <= v_target THEN 'MET' ELSE 'BREACHED' END;
    END IF;

    -- While PENDING the clock is stopped at pending_since; otherwise it runs until now.
    v_active := (COALESCE(p_pending_since, p_now) - p_created_at)
                - make_interval(secs => p_paused_seconds::double precision);
    IF v_active > v_target THEN
        RETURN 'BREACHED';
    END IF;
    IF p_pending_since IS NOT NULL THEN
        RETURN 'PAUSED';
    END IF;
    IF v_active >= v_target * 0.75 THEN
        RETURN 'AT_RISK';
    END IF;
    RETURN 'ON_TRACK';
END;
$$;

CREATE VIEW incident_sla AS
SELECT i.id AS incident_id,
       p.response_minutes AS response_target_minutes,
       i.created_at + make_interval(mins => p.response_minutes) AS response_due_at,
       sla_response_state(i.created_at, i.first_response_at, p.response_minutes, now()) AS response_state,
       p.resolution_minutes AS resolution_target_minutes,
       i.created_at + make_interval(mins => p.resolution_minutes)
           + make_interval(secs => (i.paused_seconds
               + CASE WHEN i.pending_since IS NOT NULL
                      THEN extract(epoch FROM now() - i.pending_since) ELSE 0 END)::double precision)
           AS resolution_due_at,
       sla_resolution_state(i.status, i.created_at, i.resolved_at, i.paused_seconds, i.pending_since,
                            p.resolution_minutes, now()) AS resolution_state
FROM incidents i
JOIN sla_policies p ON p.priority = i.priority;

CREATE OR REPLACE FUNCTION incidents_enforce_rules() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.status <> 'NEW' THEN
            RAISE EXCEPTION 'a new incident must start with status NEW, not %', NEW.status
                USING ERRCODE = 'OC002';
        END IF;
        IF NEW.first_response_at IS NOT NULL OR NEW.pending_since IS NOT NULL OR NEW.paused_seconds <> 0 THEN
            RAISE EXCEPTION 'the SLA clock fields are managed by the database'
                USING ERRCODE = 'OC003';
        END IF;
        RETURN NEW;
    END IF;

    IF OLD.status = 'CLOSED' THEN
        RAISE EXCEPTION 'incident % is closed and cannot be changed', OLD.id
            USING ERRCODE = 'OC001';
    END IF;

    IF NEW.requester_id <> OLD.requester_id OR NEW.created_at <> OLD.created_at THEN
        RAISE EXCEPTION 'the requester and the creation time of an incident cannot be changed'
            USING ERRCODE = 'OC003';
    END IF;

    IF NEW.first_response_at IS DISTINCT FROM OLD.first_response_at
       OR NEW.pending_since IS DISTINCT FROM OLD.pending_since
       OR NEW.paused_seconds <> OLD.paused_seconds
       OR NEW.resolved_at IS DISTINCT FROM OLD.resolved_at
       OR NEW.closed_at IS DISTINCT FROM OLD.closed_at THEN
        RAISE EXCEPTION 'the SLA clock fields are managed by the database'
            USING ERRCODE = 'OC003';
    END IF;

    IF NEW.status <> OLD.status THEN
        IF NOT incident_transition_allowed(OLD.status, NEW.status) THEN
            RAISE EXCEPTION 'invalid incident status change: % -> %', OLD.status, NEW.status
                USING ERRCODE = 'OC002';
        END IF;

        -- The first response is the moment the incident leaves NEW.
        IF OLD.status = 'NEW' THEN
            NEW.first_response_at := now();
        END IF;

        -- The resolution clock stops while PENDING and while RESOLVED.
        IF NEW.status = 'PENDING' THEN
            NEW.pending_since := now();
        ELSIF OLD.status = 'PENDING' THEN
            NEW.paused_seconds := OLD.paused_seconds + extract(epoch FROM now() - OLD.pending_since)::bigint;
            NEW.pending_since := NULL;
        END IF;

        IF NEW.status = 'RESOLVED' THEN
            NEW.resolved_at := now();
        ELSIF OLD.status = 'RESOLVED' AND NEW.status = 'REOPENED' THEN
            NEW.paused_seconds := OLD.paused_seconds + extract(epoch FROM now() - OLD.resolved_at)::bigint;
        ELSIF NEW.status = 'CLOSED' THEN
            NEW.closed_at := now();
        END IF;
    END IF;

    NEW.updated_at := now();
    RETURN NEW;
END;
$$;
