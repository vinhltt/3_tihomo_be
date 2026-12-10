-- Canonical schema listing: one line per object, order-independent (column order ignored on purpose).
-- Excludes migration history tables and objects owned by extensions. Used by schema-diff.sh.
WITH ex(rel) AS (VALUES ('__EFMigrationsHistory'), ('flyway_schema_history')),
ns AS (
  SELECT oid, nspname FROM pg_namespace
  WHERE nspname NOT IN ('pg_catalog', 'information_schema')
    AND nspname NOT LIKE 'pg\_toast%' AND nspname NOT LIKE 'pg\_temp%'
),
ext_owned AS (SELECT objid FROM pg_depend WHERE deptype = 'e'),
t AS (
  SELECT c.oid, ns.nspname, c.relname, c.relkind
  FROM pg_class c JOIN ns ON ns.oid = c.relnamespace
  WHERE c.relname NOT IN (SELECT rel FROM ex) AND c.oid NOT IN (SELECT objid FROM ext_owned)
)
SELECT line FROM (
  SELECT format('extension %s', extname) FROM pg_extension WHERE extname <> 'plpgsql'
  UNION ALL
  SELECT format('relation %s.%s kind=%s', nspname, relname, relkind)
  FROM t WHERE relkind IN ('r', 'p', 'v', 'm', 'S', 'f')
  UNION ALL
  SELECT format('column %s.%s.%s %s%s%s%s%s', t.nspname, t.relname, a.attname,
           format_type(a.atttypid, a.atttypmod),
           CASE WHEN a.attnotnull THEN ' NOT NULL' ELSE '' END,
           CASE WHEN a.attidentity <> '' THEN ' IDENTITY(' || a.attidentity::text || ')' ELSE '' END,
           CASE WHEN a.attgenerated <> '' THEN ' GENERATED(' || a.attgenerated::text || ')' ELSE '' END,
           COALESCE(' DEFAULT ' || pg_get_expr(d.adbin, d.adrelid), ''))
  FROM t
  JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum > 0 AND NOT a.attisdropped
  LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
  WHERE t.relkind IN ('r', 'p', 'v', 'm', 'f')
  UNION ALL
  SELECT format('constraint %s.%s.%s %s', t.nspname, t.relname, co.conname, pg_get_constraintdef(co.oid))
  FROM pg_constraint co JOIN t ON t.oid = co.conrelid
  UNION ALL
  SELECT format('index %s.%s %s', t.nspname, ic.relname, pg_get_indexdef(i.indexrelid))
  FROM pg_index i JOIN t ON t.oid = i.indrelid JOIN pg_class ic ON ic.oid = i.indexrelid
  UNION ALL
  SELECT format('trigger %s.%s.%s %s', t.nspname, t.relname, tg.tgname, pg_get_triggerdef(tg.oid))
  FROM pg_trigger tg JOIN t ON t.oid = tg.tgrelid
  WHERE NOT tg.tgisinternal
  UNION ALL
  SELECT format('function %s.%s(%s) md5=%s', ns.nspname, p.proname,
           pg_get_function_identity_arguments(p.oid), md5(pg_get_functiondef(p.oid)))
  FROM pg_proc p JOIN ns ON ns.oid = p.pronamespace
  WHERE p.prokind IN ('f', 'p') AND p.oid NOT IN (SELECT objid FROM ext_owned)
  UNION ALL
  SELECT format('enum %s.%s (%s)', ns.nspname, ty.typname,
           (SELECT string_agg(e.enumlabel, ',' ORDER BY e.enumsortorder) FROM pg_enum e WHERE e.enumtypid = ty.oid))
  FROM pg_type ty JOIN ns ON ns.oid = ty.typnamespace
  WHERE ty.typtype = 'e' AND ty.oid NOT IN (SELECT objid FROM ext_owned)
  UNION ALL
  SELECT format('domain %s.%s %s', ns.nspname, ty.typname, format_type(ty.typbasetype, ty.typtypmod))
  FROM pg_type ty JOIN ns ON ns.oid = ty.typnamespace
  WHERE ty.typtype = 'd' AND ty.oid NOT IN (SELECT objid FROM ext_owned)
) s(line)
ORDER BY line COLLATE "C";
