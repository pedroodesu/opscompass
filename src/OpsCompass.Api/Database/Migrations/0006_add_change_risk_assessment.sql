-- 0006: risk assessment of change requests (yes/no questionnaire with a score).
-- The database computes the score and the level, so a client can never choose them.
-- "Yes" always means more risk. Error code OC004: the answers are incomplete or not valid.

CREATE TABLE risk_questions (
    code     text     PRIMARY KEY,
    prompt   text     NOT NULL,
    weight   integer  NOT NULL CHECK (weight BETWEEN 1 AND 100),
    position smallint NOT NULL UNIQUE
);

INSERT INTO risk_questions (code, prompt, weight, position) VALUES
    ('PRODUCTION_IMPACT', 'Does it affect a production service used by many people?', 25, 1),
    ('DOWNTIME', 'Does it require downtime?', 20, 2),
    ('NO_ROLLBACK', 'Is it missing a tested rollback plan?', 25, 3),
    ('NOT_TESTED', 'Was it left untested outside production?', 15, 4),
    ('SENSITIVE_DATA', 'Does it touch sensitive or personal data?', 10, 5),
    ('BUSINESS_HOURS', 'Must it run during business hours?', 5, 6);

CREATE TABLE change_risk_assessments (
    change_id   bigint      PRIMARY KEY REFERENCES change_requests (id) ON DELETE RESTRICT,
    answers     jsonb       NOT NULL,
    score       integer     NOT NULL,
    risk_level  text        NOT NULL CHECK (risk_level IN ('LOW', 'MEDIUM', 'HIGH')),
    assessed_by uuid        NOT NULL REFERENCES users (id) ON DELETE RESTRICT,
    assessed_at timestamptz NOT NULL DEFAULT now()
);

CREATE FUNCTION change_risk_enforce_rules() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE
    v_change_id bigint;
    v_status    text;
BEGIN
    IF TG_OP = 'DELETE' THEN
        v_change_id := OLD.change_id;
    ELSE
        v_change_id := NEW.change_id;
    END IF;

    IF TG_OP = 'UPDATE' AND NEW.change_id <> OLD.change_id THEN
        RAISE EXCEPTION 'an assessment cannot be moved to another change' USING ERRCODE = 'OC003';
    END IF;

    -- The lock stops the change from being submitted while its assessment is being written.
    SELECT status INTO v_status FROM change_requests WHERE id = v_change_id FOR UPDATE;
    IF v_status <> 'DRAFT' THEN
        RAISE EXCEPTION 'the risk of change % can only be assessed in DRAFT, not in %', v_change_id, v_status
            USING ERRCODE = 'OC002';
    END IF;

    IF TG_OP = 'DELETE' THEN
        RETURN OLD;
    END IF;

    IF jsonb_typeof(NEW.answers) <> 'object' THEN
        RAISE EXCEPTION 'the answers must be an object' USING ERRCODE = 'OC004';
    END IF;

    IF EXISTS (SELECT 1 FROM risk_questions q WHERE jsonb_typeof(NEW.answers -> q.code) IS DISTINCT FROM 'boolean')
       OR EXISTS (SELECT 1 FROM jsonb_object_keys(NEW.answers) k WHERE k NOT IN (SELECT code FROM risk_questions)) THEN
        RAISE EXCEPTION 'answer every risk question, and only those, with true or false' USING ERRCODE = 'OC004';
    END IF;

    SELECT COALESCE(sum(q.weight), 0) INTO NEW.score
    FROM risk_questions q WHERE (NEW.answers ->> q.code)::boolean;

    NEW.risk_level := CASE WHEN NEW.score >= 60 THEN 'HIGH' WHEN NEW.score >= 30 THEN 'MEDIUM' ELSE 'LOW' END;
    NEW.assessed_at := now();
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_change_risk_enforce_rules
    BEFORE INSERT OR UPDATE OR DELETE ON change_risk_assessments
    FOR EACH ROW EXECUTE FUNCTION change_risk_enforce_rules();

-- A change cannot leave DRAFT for SUBMITTED without a risk assessment.
CREATE FUNCTION change_requests_require_risk() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.status = 'DRAFT' AND NEW.status = 'SUBMITTED'
       AND NOT EXISTS (SELECT 1 FROM change_risk_assessments WHERE change_id = NEW.id) THEN
        RAISE EXCEPTION 'change % needs a risk assessment before it is submitted', NEW.id USING ERRCODE = 'OC002';
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_changes_require_risk
    BEFORE UPDATE ON change_requests
    FOR EACH ROW EXECUTE FUNCTION change_requests_require_risk();
