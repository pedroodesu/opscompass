-- 0008: scheduling and implementation of changes.
-- The database keeps the planned window and records when the implementation really started and finished.
-- Error code OC006: the planned window is not valid.

ALTER TABLE change_requests
    ADD COLUMN scheduled_start timestamptz,
    ADD COLUMN scheduled_end   timestamptz,
    ADD COLUMN started_at      timestamptz,
    ADD COLUMN finished_at     timestamptz,
    ADD CONSTRAINT ck_changes_window CHECK (scheduled_end > scheduled_start),
    ADD CONSTRAINT ck_changes_window_required CHECK (
        status NOT IN ('SCHEDULED', 'IMPLEMENTING', 'COMPLETED', 'FAILED')
        OR (scheduled_start IS NOT NULL AND scheduled_end IS NOT NULL));

CREATE FUNCTION change_requests_schedule_rules() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF num_nonnulls(NEW.scheduled_start, NEW.scheduled_end, NEW.started_at, NEW.finished_at) > 0 THEN
            RAISE EXCEPTION 'a new change cannot already be scheduled or implemented' USING ERRCODE = 'OC003';
        END IF;
        RETURN NEW;
    END IF;

    IF NEW.started_at IS DISTINCT FROM OLD.started_at OR NEW.finished_at IS DISTINCT FROM OLD.finished_at THEN
        RAISE EXCEPTION 'the implementation times are set by the database' USING ERRCODE = 'OC003';
    END IF;

    IF OLD.status = 'APPROVED' AND NEW.status = 'SCHEDULED' THEN
        IF NEW.scheduled_start <= now() THEN
            RAISE EXCEPTION 'the planned start must be in the future' USING ERRCODE = 'OC006';
        END IF;
    ELSIF (NEW.scheduled_start, NEW.scheduled_end) IS DISTINCT FROM (OLD.scheduled_start, OLD.scheduled_end) THEN
        RAISE EXCEPTION 'the window is set only when an approved change is scheduled' USING ERRCODE = 'OC003';
    END IF;

    IF OLD.status = 'SCHEDULED' AND NEW.status = 'IMPLEMENTING' THEN
        NEW.started_at := now();
    ELSIF OLD.status = 'IMPLEMENTING' AND NEW.status IN ('COMPLETED', 'FAILED') THEN
        NEW.finished_at := now();
    END IF;

    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_changes_schedule_rules
    BEFORE INSERT OR UPDATE ON change_requests
    FOR EACH ROW EXECUTE FUNCTION change_requests_schedule_rules();
