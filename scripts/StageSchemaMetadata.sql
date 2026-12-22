-- READ-ONLY METADATA, not a migration. Execute only after the staging database
-- identity and read-only login have been independently verified. Never run on production.
SELECT DB_NAME() AS catalog,
 JSON_QUERY((SELECT s.name AS [schema], t.name AS [name],
   JSON_QUERY((SELECT c.name AS [name], CASE
     WHEN ty.name IN ('nvarchar','nchar') THEN ty.name+'('+CASE WHEN c.max_length=-1 THEN 'max' ELSE CONVERT(varchar(8),c.max_length/2) END+')'
     WHEN ty.name IN ('varchar','char','varbinary','binary') THEN ty.name+'('+CASE WHEN c.max_length=-1 THEN 'max' ELSE CONVERT(varchar(8),c.max_length) END+')'
     WHEN ty.name IN ('decimal','numeric') THEN ty.name+'('+CONVERT(varchar(8),c.precision)+','+CONVERT(varchar(8),c.scale)+')'
     WHEN ty.name IN ('time','datetime2','datetimeoffset') THEN ty.name+'('+CONVERT(varchar(8),c.scale)+')'
     WHEN ty.name='timestamp' THEN 'rowversion' ELSE ty.name END AS [type], c.is_nullable AS nullable
     FROM sys.columns c JOIN sys.types ty ON c.user_type_id=ty.user_type_id
     WHERE c.object_id=t.object_id ORDER BY c.column_id FOR JSON PATH)) AS columns,
   JSON_QUERY((SELECT i.name AS [name], i.is_unique AS [unique], i.is_primary_key AS [primary], i.is_disabled AS disabled,
     JSON_QUERY((SELECT c.name AS [name] FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
       WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0 ORDER BY ic.key_ordinal FOR JSON PATH)) AS columns
     FROM sys.indexes i WHERE i.object_id=t.object_id AND i.name IS NOT NULL AND i.is_hypothetical=0
     ORDER BY i.name FOR JSON PATH)) AS indexes,
   JSON_QUERY((SELECT f.name AS [name], f.is_disabled AS disabled, f.is_not_trusted AS untrusted, rs.name AS principalSchema, rt.name AS principalTable,
     f.delete_referential_action_desc AS deleteAction,
     JSON_QUERY((SELECT pc.name AS [name], rc.name AS principalName FROM sys.foreign_key_columns fc
       JOIN sys.columns pc ON pc.object_id=fc.parent_object_id AND pc.column_id=fc.parent_column_id
       JOIN sys.columns rc ON rc.object_id=fc.referenced_object_id AND rc.column_id=fc.referenced_column_id
       WHERE fc.constraint_object_id=f.object_id ORDER BY fc.constraint_column_id FOR JSON PATH)) AS columns
     FROM sys.foreign_keys f JOIN sys.tables rt ON f.referenced_object_id=rt.object_id JOIN sys.schemas rs ON rt.schema_id=rs.schema_id
     WHERE f.parent_object_id=t.object_id ORDER BY f.name FOR JSON PATH)) AS foreignKeys,
   JSON_QUERY((SELECT c.name AS [name],c.is_disabled AS disabled,c.is_not_trusted AS untrusted
     FROM sys.check_constraints c WHERE c.parent_object_id=t.object_id ORDER BY c.name FOR JSON PATH)) AS checks,
   JSON_QUERY((SELECT o.name AS [name] FROM sys.objects o WHERE o.parent_object_id=t.object_id AND o.type IN ('C','D','F','PK','UQ')
     ORDER BY o.name FOR JSON PATH)) AS constraints
   FROM sys.tables t JOIN sys.schemas s ON t.schema_id=s.schema_id WHERE t.is_ms_shipped=0 ORDER BY s.name,t.name FOR JSON PATH)) AS tables,
 JSON_QUERY((SELECT s.name AS [schema],v.name AS [name] FROM sys.views v JOIN sys.schemas s ON v.schema_id=s.schema_id WHERE v.is_ms_shipped=0 ORDER BY s.name,v.name FOR JSON PATH)) AS views,
 JSON_QUERY((SELECT s.name AS [schema],o.name AS [name],tr.is_disabled AS disabled
   FROM sys.triggers tr JOIN sys.objects o ON tr.object_id=o.object_id JOIN sys.schemas s ON o.schema_id=s.schema_id
   WHERE tr.parent_class=1 AND tr.is_ms_shipped=0 ORDER BY s.name,o.name FOR JSON PATH)) AS triggers
FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
