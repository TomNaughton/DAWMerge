using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>
/// Format-agnostic three-way merge: takes three lifted project graphs and produces the merged graph,
/// the ordered operation list, conflicts, auto-resolutions and statistics. Pure (no I/O) and
/// deterministic for identical inputs.
/// </summary>
public static class ThreeWayMergeEngine
{
    public static MergeResult Merge(
        ProjectGraph baseGraph,
        ProjectGraph ours,
        ProjectGraph theirs,
        MergeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(baseGraph);
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(theirs);
        options ??= MergeOptions.Default;
        if (!string.Equals(ours.FormatId, theirs.FormatId, StringComparison.Ordinal)
            || !string.Equals(ours.FormatId, baseGraph.FormatId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Cannot merge project graphs of different formats ('{baseGraph.FormatId}', '{ours.FormatId}', '{theirs.FormatId}').");
        }

        var context = new MergeContext(baseGraph, ours, theirs, options);
        var session = new MergeSession(context, EntityMatcher.Match(baseGraph, ours, theirs));
        return session.Run();
    }

    private sealed class MergeSession
    {
        private readonly MergeContext _context;
        private readonly EntityMatching _matching;
        private readonly Dictionary<EntityId, EntityPlan> _plansByOriginal = [];
        private readonly Dictionary<EntityId, (EntityPlan Plan, DonorSide? Side)> _plansByMerged = [];
        private readonly Dictionary<EntityId, ProjectEntity> _mergedEntities = [];
        private readonly HashSet<EntityId> _built = [];
        private readonly EntityId _rootId;

        public MergeSession(MergeContext context, EntityMatching matching)
        {
            _context = context;
            _matching = matching;
            _rootId = context.Ours.RootId;
        }

        public MergeResult Run()
        {
            foreach (var triple in _matching.Triples)
            {
                CreateTriplePlan(triple);
            }

            foreach (var triple in _matching.OursOnly)
            {
                CreateAdditionPlan(triple, DonorSide.Ours, _context.Ours);
            }

            foreach (var triple in _matching.TheirsOnly)
            {
                CreateAdditionPlan(triple, DonorSide.Theirs, _context.Theirs);
            }

            IndexPlans();
            ResolveParents();

            if (_plansByOriginal.TryGetValue(_rootId, out var rootPlan))
            {
                BuildChild(rootPlan.MergedId, rootPlan, null, null, 0);
            }

            var graph = BuildMergedGraph();
            var stats = BuildStats(graph);
            var status = ComputeStatus();
            return new MergeResult(
                _context.Base,
                _context.Ours,
                _context.Theirs,
                graph,
                _context.Operations,
                _context.Conflicts,
                _context.AutoResolutions,
                stats,
                status,
                _context.Options);
        }

        private void CreateAdditionPlan(EntityTriple triple, DonorSide side, ProjectGraph donorGraph)
        {
            var entity = side == DonorSide.Ours ? triple.Ours! : triple.Theirs!;
            var plan = new EntityPlan
            {
                OriginalId = triple.Id,
                Triple = triple,
                Kind = entity.Kind,
                Survives = true,
                IsAddition = true,
                ParentOriginalId = entity.Parent,
            };
            var mergedId = _context.IdAllocator.Allocate(entity.Kind, triple.Id, side);
            plan.MergedId = mergedId;
            plan.SideMergedIds[side] = mergedId;
            plan.Snapshots[side] = EntitySnapshot.Capture(donorGraph, triple.Id);
            _plansByOriginal[triple.Id] = plan;
        }

        private void IndexPlans()
        {
            foreach (var plan in _plansByOriginal.Values)
            {
                if (!plan.Survives)
                {
                    continue;
                }

                if (plan.IsAddition)
                {
                    foreach (var pair in plan.SideMergedIds)
                    {
                        _plansByMerged[pair.Value] = (plan, pair.Key);
                    }
                }
                else
                {
                    _plansByMerged[plan.MergedId] = (plan, null);
                }
            }
        }

        private void ResolveParents()
        {
            foreach (var plan in _plansByOriginal.Values)
            {
                if (!plan.Survives || plan.ParentOriginalId is not { } parentOriginal)
                {
                    continue;
                }

                if (_plansByOriginal.TryGetValue(parentOriginal, out var parentPlan) && parentPlan.Survives)
                {
                    plan.ParentMergedId = parentPlan.MergedId;
                }
                else if (parentOriginal == _rootId)
                {
                    plan.ParentMergedId = _rootId;
                }
            }
        }

        private void CreateTriplePlan(EntityTriple triple)
        {
            var baseEntity = triple.Base;
            var ours = triple.Ours;
            var theirs = triple.Theirs;
            var primary = ours ?? theirs ?? baseEntity!;
            var plan = new EntityPlan
            {
                OriginalId = triple.Id,
                MergedId = triple.Id,
                Triple = triple,
                Kind = primary.Kind,
            };
            _plansByOriginal[triple.Id] = plan;

            if (triple.Id == _rootId)
            {
                plan.Survives = true;
                plan.IsNormal = true;
                plan.ParentOriginalId = null;
                return;
            }

            plan.ParentOriginalId = DecideParentOriginal(triple);
            var hasBase = baseEntity is not null;
            var hasOurs = ours is not null;
            var hasTheirs = theirs is not null;

            if (hasBase && hasOurs && hasTheirs)
            {
                plan.Survives = true;
                ApplyCoverage(plan, baseEntity!, ours!, theirs!);
                return;
            }

            if (hasBase && hasOurs && !hasTheirs)
            {
                ApplyDeleteModify(plan, triple, baseEntity!, ours!, DonorSide.Ours);
                return;
            }

            if (hasBase && !hasOurs && hasTheirs)
            {
                ApplyDeleteModify(plan, triple, baseEntity!, theirs!, DonorSide.Theirs);
                return;
            }

            if (hasBase)
            {
                RemovePlan(plan);
                return;
            }

            if (hasOurs && hasTheirs)
            {
                ApplyAddAdd(plan, triple, ours!, theirs!);
                return;
            }

            if (hasOurs || hasTheirs)
            {
                var side = hasOurs ? DonorSide.Ours : DonorSide.Theirs;
                plan.Survives = true;
                plan.IsWholesale = true;
                plan.WholesaleDonor = side;
                return;
            }

            RemovePlan(plan);
        }

        private void ApplyCoverage(EntityPlan plan, ProjectEntity baseEntity, ProjectEntity ours, ProjectEntity theirs)
        {
            var coverage = CoverageVerifier.Check(baseEntity, ours, theirs);
            if (!coverage.HasAnyGap)
            {
                plan.IsNormal = true;
                return;
            }

            var gapOurs = coverage.HasGap(DonorSide.Ours);
            var gapTheirs = coverage.HasGap(DonorSide.Theirs);
            plan.IsWholesale = true;
            if (gapOurs && gapTheirs)
            {
                if (ours.NativeDigest == theirs.NativeDigest)
                {
                    plan.WholesaleDonor = DonorSide.Ours;
                    _context.RecordAutoResolution(new AutoResolution(
                        "coverage.identical", plan.MergedId, null, MergeSources.Ours));
                }
                else
                {
                    var conflict = MergeConflictFactory.CreateEntityConflict(
                        plan.MergedId,
                        _context.KeyOf(plan.MergedId),
                        ConflictKind.OpaqueChange,
                        "Both sides changed native content the adapter did not lift.",
                        scope: BuildScopeSafe(plan.MergedId, null, null));
                    var resolved = _context.RecordConflict(conflict);
                    var option = resolved.Resolution?.OptionId ?? MergeConflictFactory.OptionOurs;
                    plan.WholesaleDonor = option == MergeConflictFactory.OptionTheirs
                        ? DonorSide.Theirs
                        : DonorSide.Ours;
                }
            }
            else if (gapOurs)
            {
                plan.WholesaleDonor = DonorSide.Ours;
                _context.RecordAutoResolution(new AutoResolution(
                    "coverage.ours", plan.MergedId, null, MergeSources.Ours));
            }
            else
            {
                plan.WholesaleDonor = DonorSide.Theirs;
                _context.RecordAutoResolution(new AutoResolution(
                    "coverage.theirs", plan.MergedId, null, MergeSources.Theirs));
            }
        }

        private void ApplyDeleteModify(
            EntityPlan plan,
            EntityTriple triple,
            ProjectEntity baseEntity,
            ProjectEntity present,
            DonorSide presentSide)
        {
            if (!EntityChanged(baseEntity, present))
            {
                RemovePlan(plan);
                return;
            }

            var conflict = MergeConflictFactory.CreateEntityConflict(
                triple.Id,
                _context.KeyOf(triple.Id),
                ConflictKind.DeleteModify,
                presentSide == DonorSide.Ours
                    ? "Deleted on theirs, modified on ours."
                    : "Deleted on ours, modified on theirs.",
                scope: BuildScopeSafe(triple.Id, null, null));
            var resolved = _context.RecordConflict(conflict);
            var option = resolved.Resolution?.OptionId ?? MergeConflictFactory.OptionOurs;
            if (option == MergeConflictFactory.OptionBase)
            {
                plan.Survives = true;
                plan.IsWholesale = true;
                plan.WholesaleFromBase = true;
                return;
            }

            var takesPresentSide = option == (presentSide == DonorSide.Ours
                ? MergeConflictFactory.OptionOurs
                : MergeConflictFactory.OptionTheirs);
            if (!takesPresentSide)
            {
                RemovePlan(plan);
                return;
            }

            plan.Survives = true;
            plan.IsWholesale = true;
            plan.WholesaleDonor = presentSide;
        }

        private void ApplyAddAdd(EntityPlan plan, EntityTriple triple, ProjectEntity ours, ProjectEntity theirs)
        {
            var conflict = MergeConflictFactory.CreateEntityConflict(
                triple.Id,
                _context.KeyOf(triple.Id),
                ConflictKind.AddAdd,
                "Both sides added an entity with the same id.");
            var resolved = _context.RecordConflict(conflict);
            var option = resolved.Resolution?.OptionId ?? MergeConflictFactory.OptionOurs;
            plan.Survives = true;
            plan.IsAddition = true;
            plan.ParentOriginalId = ours.Parent ?? theirs.Parent;
            if (option == MergeConflictFactory.OptionTheirs)
            {
                AddSideSnapshot(plan, DonorSide.Theirs, _context.Theirs, theirs.Id);
            }
            else if (option == MergeConflictFactory.OptionBoth)
            {
                AddSideSnapshot(plan, DonorSide.Ours, _context.Ours, ours.Id);
                AddSideSnapshot(plan, DonorSide.Theirs, _context.Theirs, theirs.Id);
            }
            else
            {
                AddSideSnapshot(plan, DonorSide.Ours, _context.Ours, ours.Id);
            }
        }

        private void AddSideSnapshot(EntityPlan plan, DonorSide side, ProjectGraph donorGraph, EntityId originalId)
        {
            var mergedId = _context.IdAllocator.Allocate(plan.Kind, originalId, side);
            plan.SideMergedIds[side] = mergedId;
            plan.Snapshots[side] = EntitySnapshot.Capture(donorGraph, originalId);
            if (plan.SideMergedIds.Count == 1)
            {
                plan.MergedId = mergedId;
            }
        }

        private void RemovePlan(EntityPlan plan)
        {
            plan.Survives = false;
            _context.RecordOperation(new RemoveEntityOperation(plan.MergedId));
        }

        private EntityId? DecideParentOriginal(EntityTriple triple)
        {
            var b = triple.Base;
            var o = triple.Ours;
            var t = triple.Theirs;
            if (b is null)
            {
                if (o is not null && t is not null && o.Parent != t.Parent)
                {
                    var conflict = MergeConflictFactory.CreateEntityConflict(
                        triple.Id,
                        _context.KeyOf(triple.Id),
                        ConflictKind.ParentChange,
                        "Both sides added the entity under different parents.");
                    var resolved = _context.RecordConflict(conflict);
                    var option = resolved.Resolution?.OptionId ?? MergeConflictFactory.OptionOurs;
                    return option == MergeConflictFactory.OptionTheirs ? t.Parent : o.Parent;
                }

                return (o ?? t)?.Parent;
            }

            var bp = b.Parent;
            var op = o?.Parent ?? bp;
            var tp = t?.Parent ?? bp;
            if (op == tp)
            {
                return op;
            }

            if (op == bp)
            {
                return tp;
            }

            if (tp == bp)
            {
                return op;
            }

            var moveConflict = MergeConflictFactory.CreateEntityConflict(
                triple.Id,
                _context.KeyOf(triple.Id),
                ConflictKind.MoveMove,
                "Both sides moved the entity to different parents.");
            var moveResolved = _context.RecordConflict(moveConflict);
            var moveOption = moveResolved.Resolution?.OptionId ?? MergeConflictFactory.OptionOurs;
            return moveOption == MergeConflictFactory.OptionTheirs ? tp : op;
        }

        private static bool EntityChanged(ProjectEntity baseEntity, ProjectEntity side)
        {
            if (baseEntity.NativeDigest != side.NativeDigest)
            {
                return true;
            }

            if (!string.Equals(baseEntity.Name, side.Name, StringComparison.Ordinal))
            {
                return true;
            }

            if (baseEntity.Children.Count != side.Children.Count)
            {
                return true;
            }

            for (var index = 0; index < baseEntity.Children.Count; index++)
            {
                if (baseEntity.Children[index] != side.Children[index])
                {
                    return true;
                }
            }

            if (baseEntity.Fields.Count != side.Fields.Count)
            {
                return true;
            }

            foreach (var pair in baseEntity.Fields)
            {
                if (!side.Fields.TryGetValue(pair.Key, out var value)
                    || !FieldValueComparer.TolerantDefault.Equals(pair.Value, value))
                {
                    return true;
                }
            }

            return false;
        }

        private void RecordReorderIfNeeded(EntityPlan plan, EntityTriple triple, IReadOnlyList<EntityId> orderedChildren)
        {
            if (triple.Ours is null)
            {
                return;
            }

            var oursOrder = ChildListFrom(triple.Ours.Children, plan.MergedId, DonorSide.Ours);
            var oursSet = new HashSet<EntityId>(oursOrder);
            var mergedExisting = new List<EntityId>(orderedChildren.Count);
            foreach (var child in orderedChildren)
            {
                if (oursSet.Contains(child))
                {
                    mergedExisting.Add(child);
                }
            }

            var orderedSet = new HashSet<EntityId>(orderedChildren);
            var oursExisting = new List<EntityId>(oursOrder.Count);
            foreach (var child in oursOrder)
            {
                if (orderedSet.Contains(child))
                {
                    oursExisting.Add(child);
                }
            }

            if (mergedExisting.Count == oursExisting.Count && mergedExisting.SequenceEqual(oursExisting))
            {
                return;
            }

            _context.RecordOperation(new ReorderOperation(plan.MergedId, orderedChildren));
        }

        private void BuildChild(EntityId mergedId, EntityPlan plan, DonorSide? side, EntityId? parentMergedId, int orderIndex)
        {
            if (!_built.Add(mergedId))
            {
                return;
            }

            if (plan.IsWholesale)
            {
                CopyWholesale(plan, parentMergedId);
                return;
            }

            if (plan.IsAddition)
            {
                BuildAddition(plan, side ?? DonorSide.Ours, mergedId, parentMergedId, orderIndex);
                return;
            }

            BuildNormal(plan, parentMergedId, orderIndex);
        }

        private IReadOnlyList<EntityId> BuildChildOrder(EntityPlan plan)
        {
            var triple = plan.Triple;
            if (triple is null)
            {
                return [];
            }

            var baseList = ChildListFrom(triple.Base?.Children, plan.MergedId, null);
            var oursList = ChildListFrom(triple.Ours?.Children, plan.MergedId, DonorSide.Ours);
            var theirsList = ChildListFrom(triple.Theirs?.Children, plan.MergedId, DonorSide.Theirs);
            CompleteSideList(oursList, baseList);
            CompleteSideList(theirsList, baseList);
            var additionsOurs = AdditionListFrom(triple.Ours?.Children, plan.MergedId, DonorSide.Ours);
            var additionsTheirs = AdditionListFrom(triple.Theirs?.Children, plan.MergedId, DonorSide.Theirs);
            var result = SequenceMerger.Merge(
                plan.MergedId,
                _context.KeyOf(plan.MergedId),
                baseList,
                oursList,
                theirsList,
                additionsOurs,
                additionsTheirs,
                conflict => _context.OptionFor(conflict));
            if (result.Conflict is null)
            {
                return result.Order;
            }

            if (plan.Kind == EntityKind.Scene || plan.Kind == EntityKind.Locator)
            {
                _context.RecordAutoResolution(new AutoResolution(
                    "policy.union", plan.MergedId, null, MergeSources.Ours));
                return result.OursOrder;
            }

            _context.RecordConflict(result.Conflict);
            return result.Order;
        }

        private List<EntityId> ChildListFrom(
            IReadOnlyList<EntityId>? source,
            EntityId parentMergedId,
            DonorSide? side)
        {
            var list = new List<EntityId>();
            if (source is null)
            {
                return list;
            }

            foreach (var childId in source)
            {
                if (!_plansByOriginal.TryGetValue(childId, out var childPlan)
                    || !childPlan.Survives
                    || childPlan.ParentMergedId != parentMergedId)
                {
                    continue;
                }

                var merged = MergedIdFor(childPlan, side);
                if (merged is not null)
                {
                    list.Add(merged.Value);
                }
            }

            return list;
        }

        private List<EntityId> AdditionListFrom(
            IReadOnlyList<EntityId>? source,
            EntityId parentMergedId,
            DonorSide side)
        {
            var list = new List<EntityId>();
            if (source is null)
            {
                return list;
            }

            foreach (var childId in source)
            {
                if (!_plansByOriginal.TryGetValue(childId, out var childPlan)
                    || !childPlan.Survives
                    || !childPlan.IsAddition
                    || childPlan.ParentMergedId != parentMergedId)
                {
                    continue;
                }

                if (childPlan.SideMergedIds.TryGetValue(side, out var mergedId))
                {
                    list.Add(mergedId);
                }
            }

            return list;
        }

        private static EntityId? MergedIdFor(EntityPlan plan, DonorSide? side)
        {
            if (plan.IsAddition)
            {
                if (side is { } value && plan.SideMergedIds.TryGetValue(value, out var id))
                {
                    return id;
                }

                return null;
            }

            return plan.MergedId;
        }

        private static void CompleteSideList(List<EntityId> sideList, List<EntityId> baseList)
        {
            for (var index = 0; index < baseList.Count; index++)
            {
                var id = baseList[index];
                if (sideList.Contains(id))
                {
                    continue;
                }

                var insertIndex = 0;
                for (var previous = index - 1; previous >= 0; previous--)
                {
                    var previousIndex = sideList.IndexOf(baseList[previous]);
                    if (previousIndex >= 0)
                    {
                        insertIndex = previousIndex + 1;
                        break;
                    }
                }

                if (insertIndex == 0)
                {
                    for (var next = index + 1; next < baseList.Count; next++)
                    {
                        var nextIndex = sideList.IndexOf(baseList[next]);
                        if (nextIndex >= 0)
                        {
                            insertIndex = nextIndex;
                            break;
                        }
                    }
                }

                sideList.Insert(insertIndex, id);
            }
        }

        private void BuildNormal(EntityPlan plan, EntityId? parentMergedId, int orderIndex)
        {
            var triple = plan.Triple;
            if (triple is null)
            {
                return;
            }

            var orderedChildren = BuildChildOrder(plan);
            RecordReorderIfNeeded(plan, triple, orderedChildren);
            for (var index = 0; index < orderedChildren.Count; index++)
            {
                var childMerged = orderedChildren[index];
                if (!_plansByMerged.TryGetValue(childMerged, out var entry))
                {
                    continue;
                }

                BuildChild(childMerged, entry.Plan, entry.Side, plan.MergedId, index);
            }

            var fields = MergeFields(plan);
            var primary = triple.Ours ?? triple.Theirs ?? triple.Base!;
            var name = MergeName(triple.Base?.Name, triple.Ours?.Name, triple.Theirs?.Name);
            var entity = new ProjectEntity(
                plan.MergedId,
                primary.Kind,
                parentMergedId,
                name,
                orderedChildren,
                fields,
                primary.Locator,
                primary.NativeDigest,
                primary.IsOpaque);
            _mergedEntities[plan.MergedId] = entity;

            if (parentMergedId is { } parentId
                && triple.Base?.Parent is { } baseParent
                && baseParent != parentId)
            {
                _context.RecordOperation(new MoveEntityOperation(plan.MergedId, parentId, orderIndex));
            }
        }

        private Dictionary<string, FieldValue> MergeFields(EntityPlan plan)
        {
            var triple = plan.Triple!;
            var baseEntity = triple.Base;
            var oursEntity = triple.Ours;
            var theirsEntity = triple.Theirs;
            var fields = new Dictionary<string, FieldValue>(StringComparer.Ordinal);
            var names = OrderedFieldNames(baseEntity, oursEntity, theirsEntity);
            var pathSegments = PathSegmentsFor(plan.MergedId);
            var primary = oursEntity ?? theirsEntity ?? baseEntity!;
            foreach (var name in names)
            {
                FieldValue? baseValue = null;
                FieldValue? oursValue = null;
                FieldValue? theirsValue = null;
                if (baseEntity is not null && baseEntity.Fields.TryGetValue(name, out var b))
                {
                    baseValue = b;
                }

                if (oursEntity is not null && oursEntity.Fields.TryGetValue(name, out var o))
                {
                    oursValue = o;
                }

                if (theirsEntity is not null && theirsEntity.Fields.TryGetValue(name, out var t))
                {
                    theirsValue = t;
                }

                var current = oursValue ?? theirsValue ?? baseValue;
                var descriptor = _context.Options.DescriptorResolver?.Invoke(primary, name, current)
                    ?? FieldDescriptors.Describe(primary, name, current);
                var policy = PolicyResolver.Resolve(_context.Options.Policies, pathSegments, name, descriptor);
                var request = new FieldMergeRequest(
                    plan.MergedId,
                    _context.KeyOf(plan.MergedId),
                    descriptor,
                    baseValue,
                    oursValue,
                    theirsValue,
                    policy.Strategy,
                    BuildScopeSafe(plan.MergedId, name, descriptor),
                    _context.Options.PluginStateHook,
                    BuildPluginIdentity(primary),
                    _context.DisplayPathOf(plan.MergedId),
                    _context.Options.ProbeAllowed,
                    _context.Options.AllowResynthesis,
                    conflict => _context.OptionFor(conflict));
                var decision = FieldMerger.Merge(request);
                if (decision.Conflict is not null)
                {
                    _context.RecordConflict(decision.Conflict);
                }

                if (decision.RuleId is not null)
                {
                    _context.RecordAutoResolution(new AutoResolution(
                        decision.RuleId, plan.MergedId, name, decision.Source));
                }

                if (decision.Value is not null)
                {
                    fields[name] = decision.Value;
                }

                EmitSetFieldIfChanged(plan.MergedId, descriptor, name, baseValue, oursValue, decision);
            }

            return fields;
        }

        private static List<string> OrderedFieldNames(
            ProjectEntity? baseEntity,
            ProjectEntity? oursEntity,
            ProjectEntity? theirsEntity)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            AddFieldNames(baseEntity, names, seen);
            AddFieldNames(oursEntity, names, seen);
            AddFieldNames(theirsEntity, names, seen);
            return names;
        }

        private static void AddFieldNames(
            ProjectEntity? entity,
            List<string> names,
            HashSet<string> seen)
        {
            if (entity is null)
            {
                return;
            }

            foreach (var key in entity.Fields.Keys)
            {
                if (seen.Add(key))
                {
                    names.Add(key);
                }
            }
        }

        private void EmitSetFieldIfChanged(
            EntityId entityId,
            FieldDescriptor descriptor,
            string fieldName,
            FieldValue? baseValue,
            FieldValue? oursValue,
            FieldMergeDecision decision)
        {
            var comparer = FieldValueComparer.Tolerant(descriptor);
            if (decision.Value is null || decision.Value is NullFieldValue)
            {
                if (oursValue is not null && decision.Value is NullFieldValue)
                {
                    _context.RecordOperation(new SetFieldOperation(
                        entityId, fieldName, NullFieldValue.Instance, decision.Source));
                }

                return;
            }

            var matchesBase = baseValue is not null && comparer.Equals(baseValue, decision.Value);
            var matchesOurs = oursValue is not null && comparer.Equals(oursValue, decision.Value);
            if (matchesBase && matchesOurs)
            {
                return;
            }

            _context.RecordOperation(new SetFieldOperation(
                entityId, fieldName, decision.Value, decision.Source));
        }

        private static string? MergeName(string? baseName, string? oursName, string? theirsName)
        {
            if (string.Equals(oursName, baseName, StringComparison.Ordinal))
            {
                return theirsName;
            }

            if (string.Equals(theirsName, baseName, StringComparison.Ordinal))
            {
                return oursName;
            }

            return oursName ?? theirsName ?? baseName;
        }

        private void BuildAddition(
            EntityPlan plan,
            DonorSide side,
            EntityId mergedId,
            EntityId? parentMergedId,
            int orderIndex)
        {
            if (parentMergedId is not { } parentId || !plan.Snapshots.TryGetValue(side, out var snapshot))
            {
                return;
            }

            _context.RecordOperation(new AddEntityOperation(mergedId, parentId, orderIndex, snapshot, side));
            ImportSnapshot(snapshot, mergedId, parentId, side);
        }

        private void ImportSnapshot(
            EntitySnapshot snapshot,
            EntityId rootMergedId,
            EntityId parentMergedId,
            DonorSide side)
        {
            var map = new Dictionary<EntityId, EntityId> { [snapshot.Entity.Id] = rootMergedId };
            AllocateDescendantIds(snapshot, map, side);
            CreateImportedEntities(snapshot, parentMergedId, map);
        }

        private void AllocateDescendantIds(
            EntitySnapshot snapshot,
            Dictionary<EntityId, EntityId> map,
            DonorSide side)
        {
            foreach (var child in snapshot.Children)
            {
                var mergedId = _context.IdAllocator.Allocate(child.Entity.Kind, child.Entity.Id, side);
                map[child.Entity.Id] = mergedId;
                AllocateDescendantIds(child, map, side);
            }
        }

        private void CreateImportedEntities(
            EntitySnapshot snapshot,
            EntityId parentMergedId,
            Dictionary<EntityId, EntityId> map)
        {
            var entity = snapshot.Entity;
            var mergedId = map[entity.Id];
            var children = new List<EntityId>(snapshot.Children.Count);
            foreach (var child in snapshot.Children)
            {
                children.Add(map[child.Entity.Id]);
            }

            var fields = RemapFields(entity.Fields, map);
            _mergedEntities[mergedId] = new ProjectEntity(
                mergedId,
                entity.Kind,
                parentMergedId,
                entity.Name,
                children,
                fields,
                entity.Locator,
                entity.NativeDigest,
                entity.IsOpaque);
            foreach (var child in snapshot.Children)
            {
                CreateImportedEntities(child, mergedId, map);
            }
        }

        private static Dictionary<string, FieldValue> RemapFields(
            IReadOnlyDictionary<string, FieldValue> fields,
            Dictionary<EntityId, EntityId> map)
        {
            var result = new Dictionary<string, FieldValue>(fields.Count, StringComparer.Ordinal);
            foreach (var pair in fields)
            {
                if (pair.Value is ReferenceFieldValue reference && map.TryGetValue(reference.Target, out var newTarget))
                {
                    result[pair.Key] = new ReferenceFieldValue(newTarget);
                }
                else
                {
                    result[pair.Key] = pair.Value;
                }
            }

            return result;
        }

        private void CopyWholesale(EntityPlan plan, EntityId? parentMergedId)
        {
            if (parentMergedId is not { } parentId)
            {
                return;
            }

            var graph = plan.WholesaleFromBase
                ? _context.Base
                : plan.WholesaleDonor == DonorSide.Ours ? _context.Ours : _context.Theirs;
            if (!graph.TryGetEntity(plan.OriginalId, out _))
            {
                return;
            }

            var snapshot = EntitySnapshot.Capture(graph, plan.OriginalId);
            CopySnapshotSameIds(snapshot, plan.MergedId, parentId);
            _context.RecordOperation(new ReplaceNativeSubtreeOperation(
                plan.MergedId,
                plan.WholesaleFromBase ? null : plan.WholesaleDonor));
        }

        private void CopySnapshotSameIds(EntitySnapshot snapshot, EntityId mergedId, EntityId parentMergedId)
        {
            var entity = snapshot.Entity;
            var children = new List<EntityId>(entity.Children);
            _mergedEntities[mergedId] = new ProjectEntity(
                mergedId,
                entity.Kind,
                parentMergedId,
                entity.Name,
                children,
                entity.Fields,
                entity.Locator,
                entity.NativeDigest,
                entity.IsOpaque);
            foreach (var child in snapshot.Children)
            {
                CopySnapshotSameIds(child, child.Entity.Id, mergedId);
            }
        }

        private ProjectGraph BuildMergedGraph()
        {
            var external = new HashSet<EntityId>();
            foreach (var id in _context.Base.ExternalReferences)
            {
                external.Add(id);
            }

            foreach (var id in _context.Ours.ExternalReferences)
            {
                external.Add(id);
            }

            foreach (var id in _context.Theirs.ExternalReferences)
            {
                external.Add(id);
            }

            var report = ReferenceIntegrityChecker.Check(_mergedEntities, external, _rootId);
            foreach (var violation in report.Violations)
            {
                var conflict = MergeConflictFactory.CreateEntityConflict(
                    violation.Entity,
                    _context.KeyOf(violation.Entity),
                    ConflictKind.ReferenceIntegrity,
                    violation.Message,
                    fieldName: violation.Field,
                    scope: BuildScopeSafe(violation.Entity, violation.Field, null));
                _context.RecordConflict(conflict);
            }

            foreach (var entity in _mergedEntities.Values)
            {
                foreach (var pair in entity.Fields)
                {
                    if (pair.Value is ReferenceFieldValue reference && !_mergedEntities.ContainsKey(reference.Target))
                    {
                        external.Add(reference.Target);
                    }
                }
            }

            var builder = new ProjectGraphBuilder(
                _context.Ours.FormatId,
                _context.Ours.FormatVersion,
                _context.Ours.AdapterVersion);
            foreach (var entity in _mergedEntities.Values)
            {
                builder.AddEntity(entity);
            }

            foreach (var id in external)
            {
                builder.AddExternalReference(id);
            }

            return builder.Build().WithTimeline(_context.Ours.Timeline);
        }

        private MergeStats BuildStats(ProjectGraph graph)
        {
            var conflictsByKind = new Dictionary<ConflictKind, int>();
            foreach (var conflict in _context.Conflicts)
            {
                conflictsByKind.TryGetValue(conflict.Kind, out var count);
                conflictsByKind[conflict.Kind] = count + 1;
            }

            var autoByRule = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var auto in _context.AutoResolutions)
            {
                autoByRule.TryGetValue(auto.RuleId, out var count);
                autoByRule[auto.RuleId] = count + 1;
            }

            var added = 0;
            var removed = 0;
            var modified = 0;
            var moved = 0;
            foreach (var id in graph.Entities.Keys)
            {
                if (!_context.Base.Entities.ContainsKey(id))
                {
                    added++;
                    continue;
                }

                var merged = graph.Entity(id);
                var baseEntity = _context.Base.Entity(id);
                if (merged.Parent != baseEntity.Parent)
                {
                    moved++;
                }

                if (FieldsDiffer(baseEntity, merged)
                    || !string.Equals(baseEntity.Name, merged.Name, StringComparison.Ordinal))
                {
                    modified++;
                }
            }

            foreach (var id in _context.Base.Entities.Keys)
            {
                if (!graph.Entities.ContainsKey(id))
                {
                    removed++;
                }
            }

            var fieldsMerged = 0;
            foreach (var operation in _context.Operations)
            {
                if (operation is SetFieldOperation)
                {
                    fieldsMerged++;
                }
            }

            return new MergeStats
            {
                AddedEntities = added,
                RemovedEntities = removed,
                ModifiedEntities = modified,
                MovedEntities = moved,
                FieldsMerged = fieldsMerged,
                ConflictCount = _context.Conflicts.Count,
                AutoResolutionCount = _context.AutoResolutions.Count,
                ConflictsByKind = conflictsByKind,
                AutoResolutionsByRule = autoByRule,
            };
        }

        private MergeStateStatus ComputeStatus()
        {
            foreach (var conflict in _context.Conflicts)
            {
                if (!conflict.IsResolved)
                {
                    return MergeStateStatus.Conflicted;
                }
            }

            return _context.Conflicts.Count > 0 || _context.AutoResolutions.Count > 0
                ? MergeStateStatus.AutoResolved
                : MergeStateStatus.Clean;
        }

        private static bool FieldsDiffer(ProjectEntity left, ProjectEntity right)
        {
            if (left.Fields.Count != right.Fields.Count)
            {
                return true;
            }

            foreach (var pair in left.Fields)
            {
                if (!right.Fields.TryGetValue(pair.Key, out var value)
                    || !FieldValueComparer.TolerantDefault.Equals(pair.Value, value))
                {
                    return true;
                }
            }

            return false;
        }

        private IReadOnlyList<string> PathSegmentsFor(EntityId id)
        {
            var graph = FindGraph(id);
            return graph is null ? [] : PolicyResolver.PathSegmentsOf(graph, id);
        }

        private AcousticScope? BuildScopeSafe(EntityId id, string? fieldName, FieldDescriptor? descriptor)
        {
            var graph = FindGraph(id);
            if (graph is null)
            {
                return null;
            }

            return MergeConflictFactory.BuildScope(graph, id, fieldName, descriptor);
        }

        private ProjectGraph? FindGraph(EntityId id)
        {
            if (_context.Ours.TryGetEntity(id, out _))
            {
                return _context.Ours;
            }

            if (_context.Theirs.TryGetEntity(id, out _))
            {
                return _context.Theirs;
            }

            if (_context.Base.TryGetEntity(id, out _))
            {
                return _context.Base;
            }

            return null;
        }

        private static PluginIdentity? BuildPluginIdentity(ProjectEntity entity)
        {
            if (!entity.Fields.TryGetValue("plugin.id", out var idValue) || idValue is not TextFieldValue idText)
            {
                return null;
            }

            var format = PluginFormat.Unknown;
            if (entity.Fields.TryGetValue("plugin.format", out var formatValue)
                && formatValue is TextFieldValue formatText)
            {
                format = formatText.Value.ToLowerInvariant() switch
                {
                    "vst3" => PluginFormat.Vst3,
                    "vst2" => PluginFormat.Vst2,
                    "clap" => PluginFormat.Clap,
                    "au" => PluginFormat.Au,
                    _ => PluginFormat.Unknown,
                };
            }

            var name = entity.Fields.TryGetValue("plugin.name", out var nameValue) && nameValue is TextFieldValue nameText
                ? nameText.Value
                : null;
            var vendor = entity.Fields.TryGetValue("plugin.vendor", out var vendorValue) && vendorValue is TextFieldValue vendorText
                ? vendorText.Value
                : null;
            return new PluginIdentity(format, idText.Value, name, vendor);
        }
    }

    private sealed class EntityPlan
    {
        public EntityId OriginalId { get; init; }

        public EntityId MergedId { get; set; }

        public EntityTriple? Triple { get; init; }

        public EntityKind Kind { get; set; }

        public EntityId? ParentOriginalId { get; set; }

        public EntityId? ParentMergedId { get; set; }

        public Dictionary<DonorSide, EntityId> SideMergedIds { get; } = [];

        public Dictionary<DonorSide, EntitySnapshot> Snapshots { get; } = [];

        public bool Survives { get; set; }

        public bool IsAddition { get; set; }

        public bool IsNormal { get; set; }

        public bool IsWholesale { get; set; }

        public DonorSide WholesaleDonor { get; set; }

        public bool WholesaleFromBase { get; set; }
    }
}
