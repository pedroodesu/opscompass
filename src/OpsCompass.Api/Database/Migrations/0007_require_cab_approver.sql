-- 0007: CAB approval. Only an active user with the APPROVER role can approve or reject a change.
-- "Nobody decides on their own change" is already a constraint (ck_changes_no_self_approval, migration 0005).
-- Error code OC005: the decider is not allowed to decide.

CREATE FUNCTION change_requests_require_approver() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.status = 'PENDING_APPROVAL' AND NEW.status IN ('APPROVED', 'REJECTED')
       AND NEW.decided_by IS NOT NULL
       AND NOT EXISTS (
           SELECT 1
           FROM users u
           JOIN user_roles ur ON ur.user_id = u.id
           JOIN roles r ON r.id = ur.role_id
           WHERE u.id = NEW.decided_by AND u.is_active AND r.code = 'APPROVER') THEN
        RAISE EXCEPTION 'only an active approver (CAB member) can decide on a change' USING ERRCODE = 'OC005';
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_changes_require_approver
    BEFORE UPDATE ON change_requests
    FOR EACH ROW EXECUTE FUNCTION change_requests_require_approver();
