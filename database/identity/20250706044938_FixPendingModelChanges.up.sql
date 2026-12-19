START TRANSACTION;
UPDATE o_auth_clients SET post_logout_redirect_uris = 'http://localhost:3500,https://app.tihomo.vn', redirect_uris = 'http://localhost:3500/auth/callback,https://app.tihomo.vn/auth/callback'
WHERE id = '33333333-3333-3333-3333-333333333333';

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20250706044938_FixPendingModelChanges', '10.0.12');

COMMIT;

