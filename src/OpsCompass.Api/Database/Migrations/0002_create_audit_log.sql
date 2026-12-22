-- 0002: append-only audit trail.
-- Who (actor), when (occurred_at), what (action, entity_type, entity_id, details) and why (reason).
-- Rows can only be inserted: UPDATE, DELETE and TRUNCATE are blocked by triggers.

CREATE TABLE audit_log (
    id             bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    occurred_at    timestamptz NOT NULL DEFAULT now(),
    actor_id       uuid,
    actor_username text        NOT NULL,
    action         text        NOT NULL,
    entity_type    text,
    entity_id      text,
    reason         text,
    details        jsonb,
    CONSTRAINT fk_audit_log_actor FOREIGN KEY (actor_id) REFERENCES users (id) ON DELETE RESTRICT,
    CONSTRAINT ck_audit_log_actor_username CHECK (length(btrim(actor_username)) BETWEEN 1 AND 200),
    CONSTRAINT ck_audit_log_action_format CHECK (action ~ '^[A-Z][A-Z0-9_]{1,59}$'),
    CONSTRAINT ck_audit_log_reason CHECK (reason IS NULL OR length(btrim(reason)) BETWEEN 1 AND 500),
    CONSTRAINT ck_audit_log_entity_pair CHECK ((entity_type IS NULL) = (entity_id IS NULL))
);

CREATE INDEX ix_audit_log_occurred_at ON audit_log (occurred_at DESC);
CREATE INDEX ix_audit_log_entity ON audit_log (entity_type, entity_id);

CREATE FUNCTION audit_log_block_changes() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'audit_log is append-only: % is not allowed', TG_OP
        USING ERRCODE = 'P0001', HINT = 'Insert a new audit event instead.';
END;
$$;

CREATE TRIGGER trg_audit_log_no_update_delete
    BEFORE UPDATE OR DELETE ON audit_log
    FOR EACH ROW EXECUTE FUNCTION audit_log_block_changes();

CREATE TRIGGER trg_audit_log_no_truncate
    BEFORE TRUNCATE ON audit_log
    FOR EACH STATEMENT EXECUTE FUNCTION audit_log_block_changes();
