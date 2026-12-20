-- namespace: NexusMods.DataModel.Synchronizer
CREATE SCHEMA IF NOT EXISTS synchronizer;

-- The sources of items in the loadout.
CREATE TYPE synchronizer.ItemType AS ENUM ('Loadout', 'Game', 'Deleted', 'Intrinsic');

-- A module may be nested inside an archive inside a collection. Use the
-- same ancestor rules as LoadoutItem.IsEnabled(), including disabled parents.
CREATE OR REPLACE MACRO synchronizer.LoadoutGroups (db) AS TABLE
WITH RECURSIVE item_groups AS (
    SELECT * FROM MDB_LOADOUTITEMGROUP (Db => db)
), disabled_groups(Id) AS (
    SELECT Id FROM item_groups WHERE Disabled
    UNION
    SELECT child.Id FROM item_groups child JOIN disabled_groups parent ON child.Parent = parent.Id
)
SELECT item_groups.*, disabled_groups.Id IS NULL AS IsEnabled
FROM item_groups
LEFT JOIN disabled_groups ON item_groups.Id = disabled_groups.Id;

-- All leaf loadout items with a target path
CREATE OR REPLACE MACRO synchronizer.LeafLoadoutItems (db) AS TABLE
SELECT
  loadout_item.Id,
  loadout_item.Loadout,
  loadout_item.Parent,
  loadout_item.TargetPath,
  loadout_file.Hash,
  loadout_file.Size,
  NOT loadout_item.Disabled AND loadout_item_group.IsEnabled AS IsEnabled,
  deleted_file.Id IS NOT NULL AS IsDeleted
FROM
  MDB_LOADOUTITEMWITHTARGETPATH (Db => db) loadout_item
  LEFT JOIN synchronizer.LoadoutGroups (db) loadout_item_group ON loadout_item.Parent = loadout_item_group.Id
  LEFT JOIN MDB_DELETEDFILE (Db => db) deleted_file ON loadout_item.Id = deleted_file.Id
  LEFT JOIN MDB_LOADOUTFILE (Db => db) loadout_file on loadout_item.Id = loadout_file.Id;

-- Match OrderChanged: higher priority wins, then higher target ID, then
-- higher file ID within the same target. A missing priority still means 0.
CREATE OR REPLACE MACRO synchronizer.EnabledCandidates (db) AS TABLE
SELECT
  loadout_item.*,
  group_priority.Id AS PriorityId,
  CASE WHEN overrides_group.Id IS NULL THEN 1 ELSE 2 END AS Layer,
  (Layer, coalesce(group_priority.Priority, 0), loadout_item.Parent IS NOT NULL, loadout_item.Parent,
   loadout_item.Id IS NOT NULL, loadout_item.Id) AS SelectionKey
FROM
  synchronizer.LeafLoadoutItems (db) loadout_item
  LEFT JOIN MDB_LOADOUTITEMGROUPPRIORITY(DB => db) group_priority ON loadout_item.Parent = group_priority.Target
  LEFT JOIN MDB_LOADOUTOVERRIDESGROUP (Db => db) overrides_group ON loadout_item.Parent = overrides_group.Id
WHERE loadout_item.IsEnabled;

-- Aggregate the entire row. Independent arg_max calls skip NULL fields and
-- can attach the hash and size of a losing file to a winning deletion.
CREATE OR REPLACE MACRO synchronizer.WinningLeafLoadoutItem (db) AS TABLE
SELECT Loadout, winner.Id AS Id, winner.Parent AS Parent, winner.TargetPath AS TargetPath,
       winner.Hash AS Hash, winner.Size AS Size, winner.IsDeleted AS IsDeleted, winner.Layer AS Layer
FROM (
  SELECT Loadout, arg_max(struct_pack(Id := Id, Parent := Parent, TargetPath := TargetPath,
                                     Hash := Hash, Size := Size, IsDeleted := IsDeleted, Layer := Layer), SelectionKey) AS winner
  FROM synchronizer.EnabledCandidates (db)
  GROUP BY Loadout, TargetPath.Item2, TargetPath.Item3
);

-- All the files in the overrides group
CREATE OR REPLACE MACRO synchronizer.OverrideFiles (db) AS TABLE
SELECT
  loadout_item.*
FROM
  synchronizer.LeafLoadoutItems (db) loadout_item
  LEFT JOIN MDB_LOADOUTOVERRIDESGROUP (Db => db) overrides_group ON loadout_item.Parent = overrides_group.Id
WHERE
  overrides_group.Id IS NOT NULL;

-- All winning files in loadouts
CREATE OR REPLACE MACRO synchronizer.WinningFiles(db) as TABLE
WITH all_files AS
(
  -- Game files on Layer 0
  SELECT
    Loadout,
    NULL Id,
    {Location: nma_fnv1a_hash_short('Game'), Path: Path} Path,
    Hash,
    Size,
    'Game'::synchronizer.ItemType ItemType,
    0 Layer 
  FROM file_hashes.loadout_files(db)
  UNION
  -- Loadout files on Layer 1 and overrides on Layer 2 share one selection.
  SELECT
    loadout_item.Loadout,
    loadout_item.Id,
    {Location: loadout_item.TargetPath.Item2, Path: loadout_item.TargetPath.Item3} Path,
    loadout_item.Hash,
    loadout_item.Size,
    (CASE WHEN loadout_item.IsDeleted THEN 'Deleted' ELSE 'Loadout' END)::synchronizer.ItemType ItemType,
    loadout_item.Layer
  FROM synchronizer.WinningLeafLoadoutItem(db) loadout_item
  UNION
  -- Intrinsic files on Layer 3
  SELECT
    intrinsic_file.Loadout Loadout,
    Null Id,
    {Location: intrinsic_file.Path.Item1, Path: intrinsic_file.Path.Item2} Path,
    Null Hash,
    Null Size,
    'Intrinsic'::synchronizer.ItemType ItemType,
    3 Layer
  FROM intrinsic_files(Db=>db) intrinsic_file
)
-- A missing ID sorts before any real ID within its layer.
SELECT winner.Id AS Id, winner.Hash AS Hash, winner.Size AS Size, winner.ItemType AS ItemType, Loadout, Path
FROM (
  SELECT Loadout, Path, arg_max(struct_pack(Id := Id, Hash := Hash, Size := Size, ItemType := ItemType),
                               (Layer, Id IS NOT NULL, Id)) AS winner
  FROM all_files
  GROUP BY Loadout, Path
);

-- Highest loadout item group priority
CREATE OR REPLACE MACRO synchronizer.MaxPriority (db) AS TABLE
SELECT
  item_group.Loadout,
  coalesce(max(item_group.Priority), 0) AS MaxPriority
FROM
  MDB_LOADOUTITEMGROUPPRIORITY (Db => db) item_group
GROUP BY item_group.Loadout;

-- Gets all conflicting paths
CREATE OR REPLACE MACRO synchronizer.ConflictingPaths(db) AS TABLE
SELECT Loadout, Path, Conflicts, Conflicts[-1] AS Winner, list_slice(Conflicts, 1, -2) AS Losers
FROM (
  SELECT Loadout, {LocationId: TargetPath.Item2, Path: TargetPath.Item3} AS Path,
         list(struct_pack(PriorityId := PriorityId, LoadoutItemId := Id) ORDER BY SelectionKey) AS Conflicts
  FROM synchronizer.EnabledCandidates (db)
  GROUP BY Loadout, TargetPath.Item2, TargetPath.Item3
  HAVING count(DISTINCT (Hash, IsDeleted)) > 1
);

-- Returns all priority groups with additional per-loadout data
CREATE OR REPLACE MACRO synchronizer.PriorityGroups (db) AS TABLE
WITH
  winnersAndLosers AS (
    SELECT
      item.PriorityId AS Id,
      coalesce(list(item.LoadoutItemId) FILTER (WHERE item.LoadoutItemId = Winner.LoadoutItemId), []) AS WinningFiles,
      coalesce(list(item.LoadoutItemId) FILTER (WHERE item.LoadoutItemId <> Winner.LoadoutItemId), []) AS LosingFiles
    FROM
      synchronizer.ConflictingPaths(db) conflicting_path
      CROSS JOIN unnest(conflicting_path.Conflicts) AS entries(item)
    WHERE item.PriorityId IS NOT NULL
    GROUP BY item.PriorityId
  )
SELECT
  priority.*,
  row_number() OVER group_order AS Index,
  lag(priority.Id, 1, 0) OVER group_order AS Prev,
  lead(priority.Id, 1, 0) OVER group_order AS Next,
  coalesce(winnersAndLoser.WinningFiles, []) AS WinningFiles,
  coalesce(winnersAndLoser.LosingFiles, []) AS LosingFiles
FROM
  MDB_LOADOUTITEMGROUPPRIORITY (Db => db) priority
  LEFT JOIN winnersAndLosers winnersAndLoser ON winnersAndLoser.Id = priority.Id
  LEFT JOIN synchronizer.LoadoutGroups (db) loadout_item_group ON priority.Target = loadout_item_group.Id
WHERE loadout_item_group.IsEnabled
WINDOW group_order AS (
  PARTITION BY priority.Loadout ORDER BY coalesce(priority.Priority, 0), priority.Target NULLS FIRST, priority.Id NULLS FIRST
);
