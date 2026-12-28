-- 0005: change requests (ITIL change enablement, core).
-- The status machine and the segregation of duties rule live here, so no client can bypass them.
-- Error codes (same meaning as for incidents): OC001 final state, OC002 invalid status change,
-- OC003 field that cannot be changed.

CREATE FUNCTION change_transition_allowed(p_from text, p_to text) RETURNS boolean
LANGUAGE sql IMMUTABLE AS $$
    SELECT (p_from, p_to) IN (
        ('DRAFT', 'SUBMITTED'),
        ('DRAFT', 'CANCELLED'),
        ('SUBMITTED', 'PENDING_APPROVAL'),
        ('SUBMITTED', 'CANCELLED'),
        ('PENDING_APPROVAL', 'APPROVED'),
        ('PENDING_APPROVAL', 'REJECTED'),
        ('PENDING_APPROVAL', 'CANCELLED'),
        ('APPROVED', 'SCHEDULED'),
        ('APPROVED', 'CANCELLED'),
        ('SCHEDULED', 'IMPLEMENTING'),
        ('SCHEDULED', 'CANCELLED'),
        ('IMPLEMENTING', 'COMPLETED'),
        ('IMPLEMENTING', 'FAILED')
    )
$$;

CREATE TABLE change_requests (
    id           bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    title        text        NOT NULL,
    description  text        NOT NULL,
    change_type  text        NOT NULL,
    status       text        NOT NULL DEFAULT 'DRAFT',
    requester_id uuid        NOT NULL,
    decided_by   uuid,
    decided_at   timestamptz,
    created_at   timestamptz NOT NULL DEFAULT now(),
    updated_at   timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT fk_changes_requester FOREIGN KEY (requester_id) REFERENCES users (id) ON DELETE RESTRICT,
    CONSTRAINT fk_changes_decided_by FOREIGN KEY (decided_by) REFERENCES users (id) ON DELETE RESTRICT,
    CONSTRAINT ck_changes_title CHECK (length(btrim(title)) BETWEEN 3 AND 200),
    CONSTRAINT ck_changes_description CHECK (length(btrim(description)) BETWEEN 1 AND 5000),
    CONSTRAINT ck_changes_type CHECK (change_type IN ('STANDARD', 'NORMAL', 'EMERGENCY')),
    CONSTRAINT ck_changes_status CHECK (status IN ('DRAFT', 'SUBMITTED', 'PENDING_APPROVAL', 'APPROVED', 'REJECTED',
        'SCHEDULED', 'IMPLEMENTING', 'COMPLETED', 'FAILED', 'CANCELLED')),
    -- Segregation of duties: nobody decides on their own change.
    CONSTRAINT ck_changes_no_self_approval CHECK (decided_by IS NULL OR decided_by <> requester_id),
    -- From the decision onwards there is always a recorded decider, so the rule above cannot be skipped.
    CONSTRAINT ck_changes_decision_required CHECK (
        status NOT IN ('APPROVED', 'REJECTED', 'SCHEDULED', 'IMPLEMENTING', 'COMPLETED', 'FAILED')
        OR (decided_by IS NOT NULL AND decided_at IS NOT NULL))
);

CREATE INDEX ix_changes_status ON change_requests (status);
CREATE INDEX ix_changes_requester ON change_requests (requester_id);

CREATE FUNCTION change_requests_enforce_rules() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.status <> 'DRAFT' THEN
            RAISE EXCEPTION 'a new change must start with status DRAFT, not %', NEW.status
                USING ERRCODE = 'OC002';
        END IF;
        IF NEW.decided_by IS NOT NULL OR NEW.decided_at IS NOT NULL THEN
            RAISE EXCEPTION 'a new change cannot already have a decision' USING ERRCODE = 'OC003';
        END IF;
        RETURN NEW;
    END IF;

    IF OLD.status IN ('REJECTED', 'COMPLETED', 'FAILED', 'CANCELLED') THEN
        RAISE EXCEPTION 'change % is % and cannot be changed', OLD.id, OLD.status USING ERRCODE = 'OC001';
    END IF;

    IF NEW.requester_id <> OLD.requester_id OR NEW.created_at <> OLD.created_at THEN
        RAISE EXCEPTION 'the requester and the creation time of a change cannot be changed'
            USING ERRCODE = 'OC003';
    END IF;

    -- What is approved must be what was written: the content is frozen once the change leaves DRAFT.
    IF OLD.status <> 'DRAFT' AND (NEW.title, NEW.description, NEW.change_type)
            IS DISTINCT FROM (OLD.title, OLD.description, OLD.change_type) THEN
        RAISE EXCEPTION 'the title, description and type of a change can only be edited in DRAFT'
            USING ERRCODE = 'OC003';
    END IF;

    IF NEW.status <> OLD.status AND NOT change_transition_allowed(OLD.status, NEW.status) THEN
        RAISE EXCEPTION 'invalid change status change: % -> %', OLD.status, NEW.status
            USING ERRCODE = 'OC002';
    END IF;

    IF NEW.status IN ('APPROVED', 'REJECTED') AND OLD.status = 'PENDING_APPROVAL' THEN
        NEW.decided_at := now();
    ELSIF NEW.decided_by IS DISTINCT FROM OLD.decided_by OR NEW.decided_at IS DISTINCT FROM OLD.decided_at THEN
        RAISE EXCEPTION 'the decision is recorded only when a change is approved or rejected'
            USING ERRCODE = 'OC003';
    END IF;

    NEW.updated_at := now();
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_changes_enforce_rules
    BEFORE INSERT OR UPDATE ON change_requests
    FOR EACH ROW EXECUTE FUNCTION change_requests_enforce_rules();
