-- 0003: incidents (ITIL incident management, core).
-- Priority comes from an impact x urgency matrix and the status follows a fixed state machine.
-- Both rules live here, in the database, so no client can bypass them.
--
-- impact and urgency: 1 = HIGH, 2 = MEDIUM, 3 = LOW. priority: 1 = P1 (most critical) to 4 = P4.
-- Custom error codes raised by the trigger: OC001 closed incident, OC002 invalid status change,
-- OC003 immutable field changed.

CREATE FUNCTION incident_priority(p_impact smallint, p_urgency smallint) RETURNS smallint
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE
        WHEN p_impact = 1 AND p_urgency = 1 THEN 1
        WHEN p_impact = 1 AND p_urgency = 2 THEN 2
        WHEN p_impact = 1 AND p_urgency = 3 THEN 3
        WHEN p_impact = 2 AND p_urgency = 1 THEN 2
        WHEN p_impact = 2 AND p_urgency = 2 THEN 3
        WHEN p_impact = 2 AND p_urgency = 3 THEN 4
        WHEN p_impact = 3 AND p_urgency = 1 THEN 3
        WHEN p_impact = 3 AND p_urgency = 2 THEN 4
        WHEN p_impact = 3 AND p_urgency = 3 THEN 4
    END::smallint
$$;

CREATE FUNCTION incident_transition_allowed(p_from text, p_to text) RETURNS boolean
LANGUAGE sql IMMUTABLE AS $$
    SELECT (p_from, p_to) IN (
        ('NEW', 'IN_PROGRESS'),
        ('IN_PROGRESS', 'PENDING'),
        ('IN_PROGRESS', 'RESOLVED'),
        ('PENDING', 'IN_PROGRESS'),
        ('RESOLVED', 'CLOSED'),
        ('RESOLVED', 'REOPENED'),
        ('REOPENED', 'IN_PROGRESS')
    )
$$;

CREATE TABLE incidents (
    id           bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    title        text        NOT NULL,
    description  text        NOT NULL,
    impact       smallint    NOT NULL,
    urgency      smallint    NOT NULL,
    priority     smallint    GENERATED ALWAYS AS (incident_priority(impact, urgency)) STORED,
    status       text        NOT NULL DEFAULT 'NEW',
    requester_id uuid        NOT NULL,
    assignee_id  uuid,
    resolution   text,
    created_at   timestamptz NOT NULL DEFAULT now(),
    updated_at   timestamptz NOT NULL DEFAULT now(),
    resolved_at  timestamptz,
    closed_at    timestamptz,
    CONSTRAINT fk_incidents_requester FOREIGN KEY (requester_id) REFERENCES users (id) ON DELETE RESTRICT,
    CONSTRAINT fk_incidents_assignee FOREIGN KEY (assignee_id) REFERENCES users (id) ON DELETE RESTRICT,
    CONSTRAINT ck_incidents_title CHECK (length(btrim(title)) BETWEEN 3 AND 200),
    CONSTRAINT ck_incidents_description CHECK (length(btrim(description)) BETWEEN 1 AND 5000),
    CONSTRAINT ck_incidents_impact_range CHECK (impact BETWEEN 1 AND 3),
    CONSTRAINT ck_incidents_urgency_range CHECK (urgency BETWEEN 1 AND 3),
    CONSTRAINT ck_incidents_status CHECK (status IN ('NEW', 'IN_PROGRESS', 'PENDING', 'RESOLVED', 'CLOSED', 'REOPENED')),
    CONSTRAINT ck_incidents_assignee_required CHECK (status = 'NEW' OR assignee_id IS NOT NULL),
    CONSTRAINT ck_incidents_resolution_required CHECK (
        status NOT IN ('RESOLVED', 'CLOSED') OR (resolution IS NOT NULL AND length(btrim(resolution)) > 0))
);

CREATE INDEX ix_incidents_status ON incidents (status);
CREATE INDEX ix_incidents_requester ON incidents (requester_id);
CREATE INDEX ix_incidents_assignee ON incidents (assignee_id);

CREATE FUNCTION incidents_enforce_rules() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.status <> 'NEW' THEN
            RAISE EXCEPTION 'a new incident must start with status NEW, not %', NEW.status
                USING ERRCODE = 'OC002';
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

    IF NEW.status <> OLD.status THEN
        IF NOT incident_transition_allowed(OLD.status, NEW.status) THEN
            RAISE EXCEPTION 'invalid incident status change: % -> %', OLD.status, NEW.status
                USING ERRCODE = 'OC002';
        END IF;

        IF NEW.status = 'RESOLVED' THEN
            NEW.resolved_at := now();
        ELSIF NEW.status = 'CLOSED' THEN
            NEW.closed_at := now();
        END IF;
    END IF;

    NEW.updated_at := now();
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_incidents_enforce_rules
    BEFORE INSERT OR UPDATE ON incidents
    FOR EACH ROW EXECUTE FUNCTION incidents_enforce_rules();
