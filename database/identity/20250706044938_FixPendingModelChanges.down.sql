START TRANSACTION;
UPDATE o_auth_clients SET post_logout_redirect_uris = 'http://localhost:3333,https://app.tihomo.vn', redirect_uris = 'http://localhost:3333/auth/callback,https://app.tihomo.vn/auth/callback'
WHERE id = '33333333-3333-3333-3333-333333333333';

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20250706044938_FixPendingModelChanges';

COMMIT;

