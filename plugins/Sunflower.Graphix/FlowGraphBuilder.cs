using Microsoft.FSharp.Core;
using Sunflower.Abstractions;
using Sunflower.Dasm;
using Sunflower.Dasm.Managed;

namespace Sunflower.Graphix;
public static class FlowGraphBuilder
{
    private const string ImportsGroupId  = "imports";
    private const string IndirectGroupId = "indirect";
    private const string ExternalGroupId = "external";

    public static FlowerGraph Build(FlowGraphOptions opts)
    {
        var map = BuildVaMap(opts.Slices);
        if (map.Count == 0)
            return new FlowerGraph(GraphType.InstructionBlock, [], [], []);

        var procEntries = DetectProcedures(map, opts);
        if (procEntries.Count == 0)
            return new FlowerGraph(GraphType.InstructionBlock, [], [], []);

        var (blocks, vaToBlock) = BuildBlocks(map, procEntries, opts);
        if (blocks.Count == 0)
            return new FlowerGraph(GraphType.InstructionBlock, [], [], []);

        var (intra, external) = BuildEdges(blocks, vaToBlock, map, opts);
        return Assemble(blocks, intra, external, procEntries, opts);
    }

    private sealed record Entry(ManagedInstructionDescriptor Instr, ulong SectionVa);

    private static Dictionary<ulong, Entry> BuildVaMap(IReadOnlyList<FunctionSlice> slices)
    {
        var map = new Dictionary<ulong, Entry>();
        foreach (var slice in slices)
            foreach (var instr in slice.Instructions)
                map.TryAdd(slice.SectionVa + (ulong)instr.Offset,
                           new Entry(instr, slice.SectionVa));
        return map;
    }

    /// <summary>
    /// DirectTarget sectionVa + offset (both decoder and CFG work in
    /// section-relative offset space, so this is the canonical translation).
    /// FarTarget / RegisterTarget / MemoryTarget / JumpTableTarget 
    /// delegated to plugin-provided resolver.
    /// </summary>
    private static ulong? ResolveTargetVa(
        ManagedTargetReference t, ulong sectionVa, FlowGraphOptions opts) => t switch
    {
        ManagedDirectTarget dt => sectionVa + dt.Address,
        _ => opts.ResolveIndirectTarget?.Invoke(t),
    };

    // ═══════════════════════════ Procedure detection ═══════════════════════════

    private static HashSet<ulong> DetectProcedures(
        Dictionary<ulong, Entry> map, FlowGraphOptions opts)
    {
        var procs = new HashSet<ulong>();

        if (opts.FunctionSeeds is not null)
            foreach (var seed in opts.FunctionSeeds)
                if (map.ContainsKey(seed))
                    procs.Add(seed);

        foreach (var (_, entry) in map)
        {
            if (entry.Instr.Flow is not (ManagedFlowControl.Call or ManagedFlowControl.Branch))
                continue;

            foreach (var t in entry.Instr.Targets)
            {
                var targetVa = ResolveTargetVa(t, entry.SectionVa, opts);
                if (targetVa is not null && map.ContainsKey(targetVa.Value))
                    procs.Add(targetVa.Value);
            }
        }

        return procs;
    }

    // ═══════════════════════════ Basic blocks ═══════════════════════════

    private sealed class Block
    {
        public required ulong Start { get; init; }
        public required ulong End { get; init; }
        public required string Id { get; init; }
        public required string ProcedureId { get; init; }
        public required ulong ProcedureEntryVa { get; init; }
        public required IReadOnlyList<ManagedInstructionDescriptor> Instructions { get; init; }
        public bool IsFunctionEntry { get; init; }
        public bool IsCallTarget { get; set; }
        public bool IsJumpTarget { get; set; }
    }

    private static (List<Block>, Dictionary<ulong, Block>) BuildBlocks(
        Dictionary<ulong, Entry> map,
        HashSet<ulong> procEntries,
        FlowGraphOptions opts)
    {
        var blocks = new List<Block>();
        var vaToBlock = new Dictionary<ulong, Block>();
        var alreadyAssigned = new HashSet<ulong>();

        foreach (var procVa in procEntries.OrderBy(v => v))
        {
            if (alreadyAssigned.Contains(procVa)) continue;

            var procInstrs = CollectProcedure(map, procVa, procEntries, alreadyAssigned, opts);
            if (procInstrs.Count == 0) continue;

            var procId = $"proc_{procVa:X}";

            // Leaders = proc entry ∪ branch targets ∪ instruction-after-terminator
            var leaders = new SortedSet<ulong> { procVa };
            foreach (var (va, entry) in procInstrs)
            {
                var (instr, sectionVa) = entry;

                foreach (var t in instr.Targets)
                {
                    var tgtVa = ResolveTargetVa(t, sectionVa, opts);
                    if (tgtVa is not null && procInstrs.ContainsKey(tgtVa.Value))
                        leaders.Add(tgtVa.Value);
                }

                if (instr.Flow is ManagedFlowControl.Return or ManagedFlowControl.Trap
                                   or ManagedFlowControl.Conditional or ManagedFlowControl.Branch)
                {
                    var nextVa = va + (ulong)instr.Length;
                    if (procInstrs.ContainsKey(nextVa))
                        leaders.Add(nextVa);
                }
            }

            // Split into blocks
            var leaderList = leaders.ToList();
            for (var i = 0; i < leaderList.Count; i++)
            {
                var start = leaderList[i];
                var endExclusive = i + 1 < leaderList.Count ? leaderList[i + 1] : ulong.MaxValue;

                var instrs = procInstrs
                    .Where(kv => kv.Key >= start && kv.Key < endExclusive)
                    .OrderBy(kv => kv.Key)
                    .Select(kv => kv.Value.Instr)
                    .ToList();
                if (instrs.Count == 0) continue;

                var blockEnd = start + (ulong)instrs.Sum(x => x.Length);
                var block = new Block
                {
                    Start = start,
                    End = blockEnd,
                    Id = $"bb_{start:X}",
                    ProcedureId = procId,
                    ProcedureEntryVa = procVa,
                    Instructions = instrs,
                    IsFunctionEntry = start == procVa,
                };

                blocks.Add(block);
                vaToBlock[start] = block;
                alreadyAssigned.Add(start);
                foreach (var (va, _) in procInstrs.Where(kv => kv.Key >= start && kv.Key < endExclusive))
                    alreadyAssigned.Add(va);
            }
        }

        return (blocks, vaToBlock);
    }

    /// <summary>
    /// Walks instructions of one procedure via fall-through and branch targets.
    /// Stops at another procedure's entry, already-assigned instruction,
    /// return/trap, or off-image target.
    ///
    /// Call targets are NOT followed here ->
    ///     separate procedures.
    /// </summary>
    private static Dictionary<ulong, Entry> CollectProcedure(
        Dictionary<ulong, Entry> map,
        ulong procVa,
        HashSet<ulong> procEntries,
        HashSet<ulong> alreadyAssigned,
        FlowGraphOptions opts)
    {
        var collected = new Dictionary<ulong, Entry>();
        var worklist = new Stack<ulong>();
        worklist.Push(procVa);

        while (worklist.Count > 0)
        {
            var va = worklist.Pop();
            if (collected.ContainsKey(va)) continue;
            if (va != procVa && procEntries.Contains(va)) continue;
            if (alreadyAssigned.Contains(va)) continue;
            if (!map.TryGetValue(va, out var entry)) continue;

            collected[va] = entry;
            var (instr, sectionVa) = entry;

            if (instr.Flow is ManagedFlowControl.Return or ManagedFlowControl.Trap)
                continue;

            if (instr.Flow is ManagedFlowControl.Branch or ManagedFlowControl.Conditional)
                foreach (var t in instr.Targets)
                {
                    var tgtVa = ResolveTargetVa(t, sectionVa, opts);
                    if (tgtVa is null) continue;
                    if (!map.ContainsKey(tgtVa.Value)) continue;
                    if (tgtVa.Value != procVa && procEntries.Contains(tgtVa.Value)) continue;
                    if (alreadyAssigned.Contains(tgtVa.Value)) continue;
                    worklist.Push(tgtVa.Value);
                }

            if (instr.Flow != ManagedFlowControl.Branch)
            {
                var next = va + (ulong)instr.Length;
                if (map.ContainsKey(next)
                    && !(next != procVa && procEntries.Contains(next))
                    && !alreadyAssigned.Contains(next))
                    worklist.Push(next);
            }
        }

        return collected;
    }

    private enum EdgeKind { Fall, Jump, Cond, Call, Syscall }

    private enum ExternalNodeKind { Import, External, Indirect }

    private sealed record IntraEdge(Block Source, Block Target, EdgeKind Kind, string? Label);

    private sealed record ExternalEdge(
        Block Source, string TargetId, EdgeKind Kind, string Label, ExternalNodeKind NodeKind);

    private static (List<IntraEdge> intra, List<ExternalEdge> external) BuildEdges(
        List<Block> blocks,
        Dictionary<ulong, Block> vaToBlock,
        Dictionary<ulong, Entry> map,
        FlowGraphOptions opts)
    {
        var intra = new List<IntraEdge>();
        var external = new List<ExternalEdge>();

        var importCache   = new Dictionary<string, string>(StringComparer.Ordinal);
        var externalCache = new Dictionary<ulong, string>();
        var indirectCache = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var block in blocks)
        {
            var last = block.Instructions[^1];
            var lastVa = block.Start + (ulong)block.Instructions.SkipLast(1).Sum(x => x.Length);
            var sectionVa = map[lastVa].SectionVa;

            var targets = last.Targets
                .Select(t => ResolveTargetVa(t, sectionVa, opts))
                .Where(v => v is not null)
                .Select(v => v!.Value)
                .ToList();

            switch (last.Flow)
            {
                case ManagedFlowControl.Normal:
                case ManagedFlowControl.Syscall:
                    AddFall(block, vaToBlock, intra);
                    break;

                case ManagedFlowControl.Conditional:
                    foreach (var tgt in targets)
                        AddJumpOrExternal(block, tgt, EdgeKind.Cond,
                                          vaToBlock, intra, external, externalCache);
                    AddFall(block, vaToBlock, intra);
                    break;

                case ManagedFlowControl.Branch:
                    foreach (var tgt in targets)
                        AddJumpOrExternal(block, tgt, EdgeKind.Jump,
                                          vaToBlock, intra, external, externalCache);
                    if (targets.Count == 0)
                        external.Add(new ExternalEdge(
                            block,
                            EnsureIndirectNode(last, indirectCache),
                            EdgeKind.Jump,
                            DescribeIndirectLabel(last),
                            ExternalNodeKind.Indirect));
                    break;

                case ManagedFlowControl.Call:
                    foreach (var tgt in targets)
                    {
                        if (vaToBlock.TryGetValue(tgt, out var targetBlock))
                        {
                            targetBlock.IsCallTarget = true;
                            intra.Add(new IntraEdge(block, targetBlock, EdgeKind.Call, null));
                        }
                        else if (opts.Imports is not null && opts.Imports.TryGetValue(tgt, out var name))
                        {
                            external.Add(new ExternalEdge(
                                block,
                                EnsureImportNode(name, importCache),
                                EdgeKind.Call, name, ExternalNodeKind.Import));
                        }
                        else
                        {
                            external.Add(new ExternalEdge(
                                block,
                                EnsureExternalNode(tgt, externalCache),
                                EdgeKind.Call, $"0x{tgt:X}", ExternalNodeKind.External));
                        }
                    }
                    if (targets.Count == 0)
                        external.Add(new ExternalEdge(
                            block,
                            EnsureIndirectNode(last, indirectCache),
                            EdgeKind.Call,
                            DescribeIndirectLabel(last),
                            ExternalNodeKind.Indirect));
                    AddFall(block, vaToBlock, intra);
                    break;

                case ManagedFlowControl.Return:
                case ManagedFlowControl.Trap:
                    break;
            }
        }

        return (intra, external);
    }

    private static void AddFall(
        Block block, Dictionary<ulong, Block> vaToBlock, List<IntraEdge> intra)
    {
        var nextVa = block.End;
        if (vaToBlock.TryGetValue(nextVa, out var next) && next.ProcedureId == block.ProcedureId)
            intra.Add(new IntraEdge(block, next, EdgeKind.Fall, null));
    }

    private static void AddJumpOrExternal(
        Block block, ulong targetVa, EdgeKind kind,
        Dictionary<ulong, Block> vaToBlock,
        List<IntraEdge> intra,
        List<ExternalEdge> external,
        Dictionary<ulong, string> externalCache)
    {
        if (vaToBlock.TryGetValue(targetVa, out var targetBlock))
        {
            targetBlock.IsJumpTarget = true;
            intra.Add(new IntraEdge(block, targetBlock, kind, null));
            return;
        }

        external.Add(new ExternalEdge(
            block,
            EnsureExternalNode(targetVa, externalCache),
            kind, $"0x{targetVa:X}", ExternalNodeKind.External));
    }

    private static string EnsureImportNode(string displayName, Dictionary<string, string> cache)
    {
        if (cache.TryGetValue(displayName, out var id)) return id;
        var nodeId = $"import_{cache.Count:X4}";
        cache[displayName] = nodeId;
        return nodeId;
    }

    private static string EnsureExternalNode(ulong targetVa, Dictionary<ulong, string> cache)
    {
        if (cache.TryGetValue(targetVa, out var id)) return id;
        var nodeId = $"ext_{targetVa:X}";
        cache[targetVa] = nodeId;
        return nodeId;
    }

    private static string EnsureIndirectNode(
        ManagedInstructionDescriptor instr, Dictionary<string, string> cache)
    {
        var shape = BuildIndirectShape(instr);
        if (cache.TryGetValue(shape, out var id)) return id;
        var nodeId = $"indirect_{cache.Count:X4}";
        cache[shape] = nodeId;
        return nodeId;
    }

    private static string BuildIndirectShape(ManagedInstructionDescriptor instr)
    {
        if (instr.Targets.Length > 0)
            return string.Join("|", instr.Targets.Select(DescribeTarget));
        return instr.Operands.Length > 0
            ? instr.Operands[0].ToString() ?? "<?>"
            : "<?>";
    }

    private static string DescribeTarget(ManagedTargetReference t) => t switch
    {
        ManagedRegisterTarget rt => $"reg:{rt.RegisterName}",
        ManagedMemoryTarget mt   => $"mem:{mt.Memory.RawText}",
        ManagedJumpTableTarget   => "jumptable",
        ManagedFarTarget ft      => $"far:{ft.Segment:X4}:{ft.Offset:X}",
        _                        => "?",
    };

    private static string DescribeIndirectLabel(ManagedInstructionDescriptor instr) =>
        $"<{instr.Mnemonic} {BuildIndirectShape(instr)}>";

    private static FlowerGraph Assemble(
        List<Block> blocks,
        List<IntraEdge> intra,
        List<ExternalEdge> external,
        HashSet<ulong> procEntries,
        FlowGraphOptions opts)
    {
        var groups = new List<SubGraphGroup>();
        var nodes = new List<GraphNode>();
        var outEdges = new List<GraphEdge>();

        // 1. Procedure groups + block nodes
        foreach (var procVa in procEntries.OrderBy(v => v))
        {
            var procBlocks = blocks.Where(b => b.ProcedureEntryVa == procVa).ToList();
            if (procBlocks.Count == 0) continue;

            var title = ResolveProcedureTitle(procVa, opts);

            groups.Add(new SubGraphGroup(
                $"proc_{procVa:X}",
                title,
                FSharpOption<ulong>.Some(procVa >= opts.ImageBase ? procVa - opts.ImageBase : procVa)));

            foreach (var block in procBlocks)
                nodes.Add(BuildBlockNode(block, opts));
        }

        // 2. Virtual groups
        AddVirtualGroup(external, ExternalNodeKind.Import,
                        ImportsGroupId, "Imports", groups, nodes);
        AddVirtualGroup(external, ExternalNodeKind.External,
                        ExternalGroupId, "External", groups, nodes);
        AddVirtualGroup(external, ExternalNodeKind.Indirect,
                        IndirectGroupId, "Indirect", groups, nodes);

        // 3. Edges (dedupe)
        var dedupe = new HashSet<(string, string, string)>();

        foreach (var e in intra)
        {
            var style = StyleOf(e.Kind);
            if (!dedupe.Add((e.Source.Id, e.Target.Id, style))) continue;
            outEdges.Add(new GraphEdge(
                e.Source.Id, e.Target.Id,
                ToFSharpOption(e.Label), style));
        }

        foreach (var e in external)
        {
            var style = StyleOf(e.Kind);
            if (!dedupe.Add((e.Source.Id, e.TargetId, style))) continue;
            outEdges.Add(new GraphEdge(
                e.Source.Id, e.TargetId,
                ToFSharpOption(e.Label), style));
        }

        return new FlowerGraph(
            GraphType.InstructionBlock,
            groups.ToArray(),
            nodes.ToArray(),
            outEdges.ToArray());
    }

    private static string ResolveProcedureTitle(ulong procVa, FlowGraphOptions opts)
    {
        if (opts.Names is not null && opts.Names.TryGetValue(procVa, out var name))
            return name;
        return $"sub_{procVa:X}";
    }

    private static void AddVirtualGroup(
        List<ExternalEdge> external,
        ExternalNodeKind kind,
        string groupId,
        string groupTitle,
        List<SubGraphGroup> groups,
        List<GraphNode> nodes)
    {
        var selected = external
            .Where(e => e.NodeKind == kind)
            .GroupBy(e => e.TargetId)
            .Select(g => g.First())
            .OrderBy(e => e.TargetId, StringComparer.Ordinal)
            .ToList();

        if (selected.Count == 0) return;

        groups.Add(new SubGraphGroup(groupId, groupTitle, FSharpOption<ulong>.None));

        foreach (var e in selected)
        {
            nodes.Add(new GraphNode(
                e.TargetId,
                FSharpOption<string>.Some(groupId),
                FSharpOption<ulong>.None,
                NodeContentBuilder.InformationBlock(
                    $"[{groupTitle}]", e.Label, Array.Empty<string>())));
        }
    }

    private static GraphNode BuildBlockNode(Block block, FlowGraphOptions opts)
    {
        var label = opts.Names?.GetValueOrDefault(block.Start)
                    ?? (block.IsFunctionEntry ? $"sub_{block.Start:X}"
                        : block.IsCallTarget  ? $"sub_{block.Start:X}"
                        : block.IsJumpTarget  ? $"loc_{block.Start:X}"
                        : $"bb_{block.Start:X}");

        var lines = new List<Tuple<ulong, string>>(block.Instructions.Count + 1)
        {
            Tuple.Create(block.Start, label + ":"),
        };

        var va = block.Start;
        foreach (var instr in block.Instructions)
        {
            var text = opts.FormatInstruction?.Invoke(va, instr)
                       ?? FormatDefault(instr, opts.Architecture);
            lines.Add(Tuple.Create(va, text));
            va += (ulong)instr.Length;
        }

        return new GraphNode(
            block.Id,
            FSharpOption<string>.Some(block.ProcedureId),
            FSharpOption<ulong>.Some(block.Start >= opts.ImageBase ? block.Start - opts.ImageBase : block.Start),
            NodeContentBuilder.InstructionBlock(block.Start, block.End, lines.ToArray()));
    }

    private static string FormatDefault(ManagedInstructionDescriptor instr, IsaType arch)
    {
        if (instr.Operands.Length == 0) return instr.Mnemonic;
        var ops = instr.Operands.Select(op => OperandFormatting.FormatOperand(arch, instr.Offset, op));
        return $"{instr.Mnemonic} {string.Join(", ", ops)}";
    }

    private static string StyleOf(EdgeKind kind) => kind switch
    {
        EdgeKind.Fall    => "fall",
        EdgeKind.Jump    => "jump",
        EdgeKind.Cond    => "cond",
        EdgeKind.Call    => "call",
        EdgeKind.Syscall => "syscall",
        _                => "flow",
    };

    private static FSharpOption<string> ToFSharpOption(string? s) =>
        string.IsNullOrEmpty(s) ? FSharpOption<string>.None : FSharpOption<string>.Some(s);
}