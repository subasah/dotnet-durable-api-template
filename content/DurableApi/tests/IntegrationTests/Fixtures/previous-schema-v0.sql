-- Checked-in previous schema fixture (v0: 20260101000000_InitialSchema)
CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL,
    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
);

CREATE TABLE import_operations (
    id uuid NOT NULL,
    tenant_id character varying(128) NOT NULL,
    idempotency_key character varying(128) NOT NULL,
    payload_sha256 character(64) NOT NULL,
    original_file_name character varying(256) NOT NULL,
    byte_length bigint NOT NULL,
    declared_row_count integer NOT NULL,
    status character varying(32) NOT NULL,
    version integer NOT NULL,
    processed_rows integer NOT NULL,
    accepted_rows integer NOT NULL,
    rejected_rows integer NOT NULL,
    result_id uuid NULL,
    error_code character varying(64) NULL,
    trace_parent character varying(128) NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    completed_at timestamp with time zone NULL,
    expires_at timestamp with time zone NULL,
    tombstone_until timestamp with time zone NULL,
    CONSTRAINT "PK_import_operations" PRIMARY KEY (id)
);

CREATE TABLE accepted_order_lines (
    id uuid NOT NULL,
    tenant_id character varying(128) NOT NULL,
    operation_id uuid NOT NULL,
    row_number integer NOT NULL,
    sku character varying(64) NOT NULL,
    quantity integer NOT NULL,
    unit_price numeric(18,4) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT "PK_accepted_order_lines" PRIMARY KEY (id),
    CONSTRAINT "FK_accepted_order_lines_import_operations_operation_id" FOREIGN KEY (operation_id) REFERENCES import_operations (id) ON DELETE CASCADE
);

CREATE TABLE import_payloads (
    operation_id uuid NOT NULL,
    tenant_id character varying(128) NOT NULL,
    content bytea NOT NULL,
    sha256 character(64) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT "PK_import_payloads" PRIMARY KEY (operation_id),
    CONSTRAINT "FK_import_payloads_import_operations_operation_id" FOREIGN KEY (operation_id) REFERENCES import_operations (id) ON DELETE CASCADE
);

CREATE TABLE import_row_errors (
    id uuid NOT NULL,
    tenant_id character varying(128) NOT NULL,
    operation_id uuid NOT NULL,
    row_number integer NOT NULL,
    code character varying(64) NOT NULL,
    message character varying(512) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT "PK_import_row_errors" PRIMARY KEY (id),
    CONSTRAINT "FK_import_row_errors_import_operations_operation_id" FOREIGN KEY (operation_id) REFERENCES import_operations (id) ON DELETE CASCADE
);

CREATE TABLE import_work_items (
    operation_id uuid NOT NULL,
    tenant_id character varying(128) NOT NULL,
    state character varying(32) NOT NULL,
    lease_owner character varying(128) NULL,
    lease_expires_at timestamp with time zone NULL,
    lease_generation bigint NOT NULL,
    available_at timestamp with time zone NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT "PK_import_work_items" PRIMARY KEY (operation_id),
    CONSTRAINT "FK_import_work_items_import_operations_operation_id" FOREIGN KEY (operation_id) REFERENCES import_operations (id) ON DELETE CASCADE
);

CREATE INDEX ix_import_operations_expires_at ON import_operations (expires_at);
CREATE UNIQUE INDEX ux_import_operations_tenant_idempotency_key ON import_operations (tenant_id, idempotency_key);
CREATE INDEX "IX_accepted_order_lines_operation_id" ON accepted_order_lines (operation_id);
CREATE UNIQUE INDEX ux_accepted_order_lines_tenant_op_row ON accepted_order_lines (tenant_id, operation_id, row_number);
CREATE INDEX "IX_import_row_errors_operation_id" ON import_row_errors (operation_id);
CREATE UNIQUE INDEX ux_import_row_errors_tenant_op_row ON import_row_errors (tenant_id, operation_id, row_number);
CREATE INDEX ix_import_work_items_claim ON import_work_items (state, lease_expires_at, available_at);

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20260101000000_InitialSchema', '10.0.16');
