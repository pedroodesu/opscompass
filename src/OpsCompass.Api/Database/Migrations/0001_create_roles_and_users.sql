-- 0001: roles, users and user-role assignments.
-- Rules that must never fail live here, in the database, not only in application code.

CREATE TABLE roles (
    id   smallint PRIMARY KEY,
    code text     NOT NULL,
    name text     NOT NULL,
    CONSTRAINT uq_roles_code UNIQUE (code),
    CONSTRAINT ck_roles_code_format CHECK (code ~ '^[A-Z_]+$')
);

INSERT INTO roles (id, code, name) VALUES
    (1, 'REQUESTER',     'Requester'),
    (2, 'ANALYST',       'Analyst'),
    (3, 'APPROVER',      'Approver'),
    (4, 'AUDITOR',       'Auditor'),
    (5, 'ADMINISTRATOR', 'Administrator');

CREATE TABLE users (
    id            uuid        PRIMARY KEY DEFAULT gen_random_uuid(),
    username      text        NOT NULL,
    full_name     text        NOT NULL,
    email         text        NOT NULL,
    password_hash text        NOT NULL,
    is_active     boolean     NOT NULL DEFAULT true,
    created_at    timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_users_username UNIQUE (username),
    CONSTRAINT uq_users_email UNIQUE (email),
    CONSTRAINT ck_users_username_format CHECK (username ~ '^[a-z0-9._-]{3,50}$'),
    CONSTRAINT ck_users_email_lowercase CHECK (email = lower(email)),
    CONSTRAINT ck_users_email_format CHECK (email ~ '^[^@[:space:]]+@[^@[:space:]]+$'),
    CONSTRAINT ck_users_full_name_not_blank CHECK (length(btrim(full_name)) > 0),
    CONSTRAINT ck_users_password_hash_not_blank CHECK (length(password_hash) > 0)
);

CREATE TABLE user_roles (
    user_id uuid     NOT NULL,
    role_id smallint NOT NULL,
    CONSTRAINT pk_user_roles PRIMARY KEY (user_id, role_id),
    CONSTRAINT fk_user_roles_user FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE RESTRICT,
    CONSTRAINT fk_user_roles_role FOREIGN KEY (role_id) REFERENCES roles (id) ON DELETE RESTRICT
);

CREATE INDEX ix_user_roles_role_id ON user_roles (role_id);
