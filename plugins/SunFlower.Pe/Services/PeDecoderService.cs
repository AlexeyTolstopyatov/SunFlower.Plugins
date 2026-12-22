// CoffeeLake (C) 2026-*
//
// PE decoder: thin layer over the Intel i386 decoder (Sunflower.Dasm).
// Follows the LE decoder architecture (DecoderServiceBase -> LeDecoderService)
// but adapted to the PE nature.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Sunflower.Dasm;
using Sunflower.Dasm.Managed;
using Sunflower.Pe.Headers;
using Sunflower.Pe.Models;

namespace Sunflower.Pe.Services;

public sealed class PeDecoderService : DirectoryManager
{
    private const uint ExecutableMask = 0x20000000;
    private const string ProcedurePrefix = "procedure";
    private const string LabelPrefix = "label";

    private readonly ExportFunction[] _dumpExports;
    private readonly AddressTableModule[] _dumpIatModules = [];
    private readonly uint _entryPointRva;

    private readonly Dictionary<(int section, int off), string> _exportAt = [];

    private readonly string _filePath;
    private readonly Dictionary<uint, string> _iatSymbolByRva = [];
    private readonly Dictionary<ulong, string> _iatSymbolByVa = [];
    private readonly ImageDetails _info;
    private readonly bool _is64Bit;
    private readonly Dictionary<uint, string> _labelByVa = [];
    private readonly Dictionary<uint, uint> _pointerAt = [];
    private readonly uint[] _relocatedVas;
    private readonly ulong[] _relocatedVas64;
    private readonly PeSection[] _orderedSections;

    private readonly List<string> _results = [];
    private readonly Dictionary<uint, string> _stringAt = [];

    public readonly IsaType _targetArchitecture;
    
    private uint? _imageSizeCache;

    public PeDecoderService(
        string filePath,
        PeDumpManager dump,
        PeImportsManager imports,
        PeExportsManager exports,
        PeBaseRelocationManager relocs) : base(dump.ImageDetails)
    {
        _filePath = filePath;
        _info = dump.ImageDetails;
        _is64Bit = dump.Is64Bit;

        _targetArchitecture = dump.FileHeader.Machine switch
        {
            0x014C => IsaType.I686Protected,
            0x8664 => IsaType.Amd64,
            0x01C0 => IsaType.Aarch32,
            0xAA64 => IsaType.Aarch64,
            _ => throw new NotSupportedException("Sunflower Disassembler Backend doesn't support given architecture.")
        };
        
        _relocatedVas = relocs.RelocatedVas.ToArray();
        _relocatedVas64 = relocs.RelocatedVas64.ToArray();
        // Section order is used as a stable 1-based index across the whole service:
        //   - GetProgramText() assigns sectionNumber = i + 1
        //   - SectionOffset() returns (section = i + 1, offset)
        //   - AnalyseInstructions / ResolveLabel look up by (sectionNumber - 1)
        // All must use the same ordering; caching enforces that.
        _orderedSections = dump.PeSections.OrderBy(sr => sr.VirtualAddress).ToArray();

        _entryPointRva = _info.EntryPoint;
        _dumpExports = exports.ExportTable.Functions.ToArray();

        _dumpIatModules = imports.ImportAddressTable is null
            ? []
            : imports.ImportAddressTable.Modules.ToArray();

        // Export map = (section, offset) -> name
        foreach (var exp in _dumpExports)
        {
            var loc = SectionOffset((uint)exp.Address);
            if (loc is null) continue;
            _exportAt[(loc.Value.section, loc.Value.offset)] = exp.Name;
        }

        // IAT maps = RVA and VA forms
        foreach (var mod in _dumpIatModules)
        foreach (var func in mod.Functions)
        {
            var symbol = func.IsOrdinal
                ? $"{mod.Name}::@{func.Ordinal}"
                : $"{mod.Name}::{func.Name}";

            _iatSymbolByRva[(uint)func.SlotRva] = symbol;
            _iatSymbolByVa[unchecked(_info.ImageBase + func.SlotRva)] = symbol;
        }

        BuildPointerMap();
    }
    /// <summary>
    /// Function-entry VAs: EP + every named export. Used by CFG builders as
    /// initial procedure seeds. Independent from <see cref="CollectEntryPoints"/>
    /// (which returns section-relative offsets for the decoder).
    /// </summary>
    public IReadOnlySet<ulong> GetSeedVas()
    {
        var seeds = new HashSet<ulong>();

        if (_entryPointRva != 0 && IsInsideImage(_entryPointRva))
            seeds.Add(_info.ImageBase + _entryPointRva);

        foreach (var exp in _dumpExports)
        {
            var rva = (uint)exp.Address;
            if (IsInsideImage(rva))
                seeds.Add(_info.ImageBase + rva);
        }

        return seeds;
    }

    public Dictionary<ulong, string> GetIatMap()
    {
        return _iatSymbolByVa;
    }

    /// <summary>
    /// Export names keyed by absolute VA (image base + RVA), suitable for
    /// <see cref="Sunflower.Graphix.FlowGraphOptions.Names"/> and
    /// <see cref="Sunflower.Graphix.FlowGraphOptions.FunctionSeeds"/>.
    /// </summary>
    public IReadOnlyDictionary<ulong, string> GetExportMapByVa()
    {
        var result = new Dictionary<ulong, string>();
        foreach (var exp in _dumpExports)
        {
            var rva = (uint)exp.Address;
            if (!IsInsideImage(rva)) continue;
            var va = _info.ImageBase + rva;
            result.TryAdd(va, exp.Name);
        }
        return result;
    }

    /// <summary>
    /// Overload that resolves the 1-based section number itself. Keeps the
    /// section-relative return type so the decoder-facing contract is unchanged.
    /// </summary>
    public SortedSet<int> CollectEntryPoints(PeSection section, byte[] bytes)
    {
        var index = Array.IndexOf(_orderedSections, section);
        if (index < 0) return [];
        return CollectEntryPoints(index + 1, bytes);
    }
    private bool DumpStrings { get; set; } = true;
    private int MinStringLength { get; set; } = 4;
    private uint ImageSize => _imageSizeCache ??= ComputeImageSize();

    private uint ComputeImageSize()
    {
        if (_info.SizeOfImage > 0) return _info.SizeOfImage;
        return _info.Sections
            .Select(s => s.VirtualAddress + Math.Max(s.VirtualSize, s.SizeOfRawData))
            .DefaultIfEmpty(0u)
            .Max();
    }

    private bool IsInsideImage(uint va)
    {
        if (va < _info.ImageBase) 
            return false;
        
        return va - _info.ImageBase < ImageSize;
    }

    /// <summary>
    ///     Every relocation record tells about absolute VA fixup via storageVA
    ///     So, this method is using Relocation WORD -> makes a pointer map -> applies it for a target
    /// </summary>
    private void BuildPointerMap()
    {
        if (_relocatedVas.Length == 0) return;

        var imageEnd = _info.ImageBase + ImageSize;

        using var fs = File.OpenRead(_filePath);
        using var br = new BinaryReader(fs);

        foreach (var storageVa in _relocatedVas)
        {
            var rva = storageVa - _info.ImageBase;
            var fileOff = Offset(rva);
            if (fileOff < 0) continue;

            try
            {
                br.BaseStream.Seek(fileOff, SeekOrigin.Begin);
                var targetVa = br.ReadUInt32();
                if (targetVa >= _info.ImageBase && targetVa < imageEnd)
                    _pointerAt[storageVa] = targetVa;
            }
            catch
            {
                /* corrupted pointers are not fatal */
            }
        }
    }

    private void BuildStringMap()
    {
        _stringAt.Clear();

        foreach (var section in _info.Sections)
        {
            var bytes = ReadSectionBytes(section);
            if (bytes is null || bytes.Length == 0) continue;

            foreach (var (offset, text) in CollectAsciiStrings(bytes, MinStringLength))
            {
                var va = _info.ImageBase + section.VirtualAddress + (uint)offset;
                _stringAt[va] = text;
            }
        }
    }

    private string? GetLabelOrNullForVirtualAddress(uint va)
    {
        if (_labelByVa.TryGetValue(va, out var lbl)) return lbl;
        if (_stringAt.TryGetValue(va, out _)) return $"str_{va:X8}";

        if (!IsInsideImage(va)) return null;

        // Default "undefined" or "unnamed" label
        return $"loc_{va:X8}";
    }

    /// <summary>
    ///     Memory cell name. <c>[0x43C640]</c> where 0x43C640 is an IAT slot
    ///     might resolve to <c>Module::Procedure</c>.
    ///     <c>[0x43B5CC]</c> -> <c>dword_43B5CC</c>.
    /// </summary>
    private string? ResolveMemoryCell(uint va)
    {
        if (_iatSymbolByVa.TryGetValue(va, out var sym)) return sym;
        if (_relocatedVas.Contains(va)) return $"dword_{va:X8}";
        
        if (!_pointerAt.TryGetValue(va, out var target)) 
            return null;
        
        var targetLabel = GetLabelOrNullForVirtualAddress(target);
        return targetLabel is not null 
            ? $"dword_{targetLabel}" 
            : $"dword_{va:X8}";
    }

    public string[] GetProgramText()
    {
        var (filtered, totalRaw, totalKept) = GetIrArray();  

        _results.Add($"; Recursive descent: {totalKept} reachable / {totalRaw} decoded instructions");
        _results.Add("; Unreachable bytes are emitted as data below.");
        
        // Finalize the results
        // Render all program pseudocode
        foreach (var ds in filtered)
        {
            if (ds.Instructions is null)
            {
                _results.Add(";");
                _results.Add(
                    $"; Section#{ds.Number} ({SectionName(ds.Section)}): disassembler was failed ({ds.Error}), kept as data");
                _results.Add(";");
                var sb = new StringBuilder();
                RenderDataRange(sb, ds.Number, ds.Bytes, 0, ds.Bytes.Length);
                _results.Add(sb.ToString());
                if (DumpStrings) DumpSectionStrings(ds.Number, ds.Bytes);
                continue;
            }

            var analysed = AnalyseInstructions(ds.Number, ds.Instructions);
            RenderSection(ds.Number, ds.Section, ds.Bytes, analysed);
            if (DumpStrings) DumpSectionStrings(ds.Number, ds.Bytes);
        }

        return _results.ToArray();
    }

    internal (List<DecodedSection> sectionIRs, int totalRaw, int totalKept) GetIrArray()
    {
        if (_entryPointRva != 0)
        {
            _results.Add(";");
            _results.Add($"; Entry point: 0x{_entryPointRva:X8}");
            _results.Add(";");
        }

        var iatCount = _dumpIatModules.Sum(m => m.Functions.Count);
        if (iatCount > 0)
        {
            _results.Add(";");
            _results.Add($"; --- Import Address Table ({iatCount}) ---");
            foreach (var mod in _dumpIatModules)
            foreach (var func in mod.Functions)
            {
                var slotVa = _info.ImageBase + (uint)func.SlotRva;
                _results.Add($"; RVA {func.SlotRva:X8}  VA {slotVa:X8}  {mod.Name}!{func.Name}" +
                             $"{(func.IsOrdinal ? $" (@{func.Ordinal})" : string.Empty)}");
            }

            _results.Add(";");
        }

        BuildStringMap();

        // Pass #1
        // decode all executable sections
        var orderedSections = _info.Sections.OrderBy(s => s.VirtualAddress).ToArray();
        var decoded = new List<DecodedSection>();
        for (var i = 0; i < orderedSections.Length; i++)
        {
            var section = orderedSections[i];
            if (!IsExecutable(section)) 
                continue;

            var sectionNumber = i + 1;
            var bytes = ReadSectionBytes(section);
            if (bytes is null || bytes.Length == 0) 
                continue;

            var entryPoints = CollectEntryPoints(sectionNumber, bytes);
            try
            {
                var (instructions, entrySet) = RunAnalysisLoop(bytes, entryPoints);
                decoded.Add(new DecodedSection(sectionNumber, section, bytes, instructions, entrySet));
            }
            catch (Exception ex)
            {
                decoded.Add(new DecodedSection(sectionNumber, section, bytes, null, null, ex.Message));
            }
        }

        // Pass #2
        // recursive descent over the whole image
        var reachableVas = RunRecursiveDescent(decoded);

        // Pass #3
        // filter each section by reachability
        var filtered = new List<DecodedSection>();
        var totalRaw = 0;
        var totalKept = 0;
        foreach (var ds in decoded)
        {
            if (ds.Instructions is null)
            {
                filtered.Add(ds);
                continue;
            }

            var sectionVa = _info.ImageBase + ds.Section.VirtualAddress;
            var kept = ds.Instructions
                .Where(i => reachableVas.Contains(sectionVa + (uint)i.Offset))
                .OrderBy(i => i.Offset)
                .ToArray();

            totalRaw += ds.Instructions.Count;
            totalKept += kept.Length;
            filtered.Add(ds with { Instructions = kept });
        }

        // Pass #4
        // global label map from "defined as reachable" code
        BuildLabelMap(filtered);
        
        return (filtered, totalRaw, totalKept);
    }

    internal AnalysedInstruction[] GetAnalysedIrArray()
    {
        var (decodedSections, raw, kept) = GetIrArray();
        var analysed = new List<AnalysedInstruction>();
        
        foreach (var decodedSection in decodedSections)
        {
            analysed.AddRange(AnalyseInstructions(decodedSection.Number, decodedSection.Instructions ?? []));
        }

        return analysed.ToArray();
    }
    
    /// <summary>
    ///     File ranges of every reachable instruction across executable sections,
    ///     in raw file-offset space (PointerToRawData + section-relative offset).
    ///     Produced for the [FlowerTarget.Highlight] code-bytes overlay.
    /// </summary>
    public IReadOnlyList<(ulong FileOffset, ulong Length)> GetCodeRanges()
    {
        var (sections, _, _) = GetIrArray();

        var ranges = new List<(ulong, ulong)>();
        foreach (var ds in sections)
        {
            if (ds.Instructions is null)
                continue;

            foreach (var instr in ds.Instructions)
                ranges.Add((ds.Section.PointerToRawData + (ulong)instr.Offset, (ulong)instr.Length));
        }

        return ranges;
    }
    
    /// <summary>
    ///     Full label map after analysis
    ///     VA -> display name
    ///     ("main", export names, "procedure_*", "label_*").
    ///     Call after GetAnalysedIrArray() it fills _labelByVa as a side effect.
    /// </summary>
    public IReadOnlyDictionary<ulong, string> GetLabelMapByVa()
    {
        var result = new Dictionary<ulong, string>(_labelByVa.Count);
        foreach (var (va, name) in _labelByVa)
            result[va] = name;
        
        return result;
    }
    /// <summary>
    ///     Instruction text formatter. Called with absolute VA so the plugin
    ///     can look up preprocessed text (labels, IAT substitutions, etc.).
    ///     Return null to fall back to the default formatter.
    /// </summary>
    public Func<ulong, ManagedInstructionDescriptor, string?>? FormatInstruction { get; init; }
    
    /// <summary>
    ///     Function entry VAs: EP ("main"), exports, and every "procedure_*" label
    ///     (i.e. every decoded direct call).
    ///     Excludes "label_*" jump targets.
    ///     Call after GetAnalysedIrArray() it fills _labelByVa as a side effect.
    /// </summary>
    public IReadOnlySet<ulong> GetFunctionSeeds()
    {
        var exportNames = new HashSet<string>(_dumpExports.Select(e => e.Name), StringComparer.Ordinal);
        var seeds = new HashSet<ulong>();

        foreach (var (va, name) in _labelByVa)
        {
            if (name == "main"
                || name.StartsWith("procedure_", StringComparison.Ordinal)
                || exportNames.Contains(name))
            {
                seeds.Add(va);
            }
        }

        return seeds;
    }

    /// <summary>
    ///     Builds the set of reachable VAs by following control flow from entry points
    ///     (EP, exports, and whatever the bridge itself discovered).
    ///     Calls are followed too: every call target becomes a function entry.
    /// </summary>
    private HashSet<uint> RunRecursiveDescent(IReadOnlyList<DecodedSection> sections)
    {
        var map = new Dictionary<uint, (ManagedInstructionDescriptor Instr, uint SectionVa)>();
        foreach (var ds in sections)
        {
            if (ds.Instructions is null) continue;
            var sectionVa = _info.ImageBase + ds.Section.VirtualAddress;
            foreach (var instr in ds.Instructions)
                map.TryAdd(sectionVa + (uint)instr.Offset, (instr, sectionVa));
        }

        var reachable = new HashSet<uint>();
        var worklist = new Stack<uint>();

        foreach (var ds in sections)
        {
            if (ds.EntryPoints is null) continue;
            var sectionVa = _info.ImageBase + ds.Section.VirtualAddress;
            foreach (var offset in ds.EntryPoints)
                worklist.Push(sectionVa + (uint)offset);
        }

        while (worklist.Count > 0)
        {
            var va = worklist.Pop();
            if (!reachable.Add(va)) continue;
            if (!map.TryGetValue(va, out var entry)) continue;

            var instr = entry.Instr;
            var sectionVa = entry.SectionVa;

            if (instr.Flow is ManagedFlowControl.Return or ManagedFlowControl.Trap)
                continue;

            foreach (var dt in instr.Targets.OfType<ManagedDirectTarget>())
            {
                var target = unchecked((int)dt.Address);
                if (target < 0) continue;
                var targetVa = sectionVa + (uint)target;
                if (IsInsideImage(targetVa))
                    worklist.Push(targetVa);
            }

            if (instr.Flow == ManagedFlowControl.Branch)
                continue;

            var fallVa = sectionVa + (uint)(instr.Offset + instr.Length);
            if (IsInsideImage(fallVa))
                worklist.Push(fallVa);
        }

        return reachable;
    }

    private static bool IsBranchOrCall(ManagedInstructionDescriptor instr)
    {
        return instr.Flow is
            ManagedFlowControl.Call or
            ManagedFlowControl.Branch or
            ManagedFlowControl.Conditional;
    }

    /// <summary>
    ///     Builds <see cref="_labelByVa" /> from reachable code only!
    ///     entry points, exports, call targets, other branch targets
    /// </summary>
    private void BuildLabelMap(IReadOnlyList<DecodedSection> sections)
    {
        _labelByVa.Clear();

        if (_entryPointRva != 0)
        {
            var entryVa = _info.ImageBase + _entryPointRva;
            if (IsInsideImage(entryVa))
                _labelByVa[entryVa] = "main";
        }

        foreach (var exp in _dumpExports)
        {
            var expVa = _info.ImageBase + (uint)exp.Address;
            if (IsInsideImage(expVa) && !_labelByVa.ContainsKey(expVa))
                _labelByVa[expVa] = exp.Name;
        }

        foreach (var ds in sections)
        {
            if (ds.Instructions is null)
                continue;
            var sectionVa = _info.ImageBase + ds.Section.VirtualAddress;
            foreach (var instr in ds.Instructions)
            {
                var isCall = instr.Flow == ManagedFlowControl.Call;

                foreach (var dt in instr.Targets.OfType<ManagedDirectTarget>())
                {
                    var target = unchecked((int)dt.Address);
                    if (target < 0) continue;
                    var targetVa = sectionVa + (uint)target;
                    if (!IsInsideImage(targetVa)) continue;
                    if (_labelByVa.ContainsKey(targetVa)) continue;

                    _labelByVa[targetVa] = isCall
                        ? $"{ProcedurePrefix}_0x{targetVa:X8}"
                        : $"{LabelPrefix}_0x{targetVa:X8}";
                }
            }
        }
    }

    public static bool IsExecutable(PeSection section)
    {
        return (section.Characteristics & ExecutableMask) != 0;
    }

    private (int section, int offset)? SectionOffset(uint rva)
    {
        for (var i = 0; i < _orderedSections.Length; i++)
        {
            var section = _orderedSections[i];
            var spanSize = section.VirtualSize > section.SizeOfRawData
                ? section.VirtualSize
                : section.SizeOfRawData;
            if (spanSize == 0) continue;
            var start = (ulong)section.VirtualAddress;
            var end = start + spanSize;
            var rv = (ulong)rva;
            if (rv >= start && rv < end)
                return (i + 1, (int)(rv - start));
        }

        return null;
    }

    private byte[]? ReadSectionBytes(PeSection section)
    {
        if (section.SizeOfRawData == 0 || section.PointerToRawData == 0)
            return null;

        using var fs = File.OpenRead(_filePath);
        var available = fs.Length - section.PointerToRawData;
        if (available <= 0) return null;

        var spanSize = Math.Max(section.VirtualSize, section.SizeOfRawData);
        var size = (int)Math.Min(spanSize, Math.Min(section.SizeOfRawData, (uint)available));

        using var reader = new BinaryReader(fs);
        reader.BaseStream.Seek(section.PointerToRawData, SeekOrigin.Begin);
        return reader.ReadBytes(size);
    }

    public SortedSet<int> CollectEntryPoints(int sectionNumber, byte[] bytes)
    {
        var entryPoints = new SortedSet<int>();
        var ep = SectionOffset(_entryPointRva);
        if (ep is not null && ep.Value.section == sectionNumber)
            entryPoints.Add(ep.Value.offset);

        foreach (var exp in _dumpExports)
        {
            var eo = SectionOffset((uint)exp.Address);
            if (eo is not null && eo.Value.section == sectionNumber
                               && eo.Value.offset >= 0 && eo.Value.offset < bytes.Length)
                entryPoints.Add(eo.Value.offset);
        }

        return entryPoints;
    }

    private (IReadOnlyList<ManagedInstructionDescriptor> instructions, SortedSet<int> entrySet)
        RunAnalysisLoop(byte[] bytes, SortedSet<int> entryPoints)
    {
        var instructions = FlowerDasmFactory.RunRecursive(null, _targetArchitecture, [.. entryPoints], bytes);

        var decodedOffsets = new HashSet<int>(instructions.Select(i => i.Offset));
        var entries = new SortedSet<int>(entryPoints.Where(decodedOffsets.Contains));

        return (instructions, entries);
    }

    private IReadOnlyList<AnalysedInstruction> AnalyseInstructions(
        int sectionNumber,
        IReadOnlyList<ManagedInstructionDescriptor> instructions)
    {
        var section = _orderedSections[sectionNumber - 1];
        var sectionVaBase = _info.ImageBase + section.VirtualAddress;

        // var callTargets = new HashSet<int>(
        //     instructions
        //         .Where(i => i.Flow == ManagedFlowControl.Call)
        //         .SelectMany(i => i.Targets.OfType<ManagedDirectTarget>())
        //         .Select(t => unchecked((int)t.Address)));

        var result = new List<AnalysedInstruction>(instructions.Count);
        foreach (var instruction in instructions)
        {
            var label = ResolveLabel(sectionNumber, instruction.Offset);

            // Single-pass fixup discovery
            var opFixupByIndex = new Dictionary<int, IatFixupSite>();
            for (var i = 0; i < instruction.Operands.Length; i++)
            {
                var f = FindIatFixupForOperand(instruction.Operands[i]);
                if (f is not null) opFixupByIndex[i] = f;
            }

            var instrFixups = opFixupByIndex.Values.ToList();

            var analysedOps = new List<AnalysedOperand>(instruction.Operands.Length);
            for (var i = 0; i < instruction.Operands.Length; i++)
            {
                var op = instruction.Operands[i];
                opFixupByIndex.TryGetValue(i, out var opFixup);
                var text = FormatOperandWithSubstitution(instruction, op, opFixup, sectionVaBase);
                analysedOps.Add(new AnalysedOperand(text));
            }

            result.Add(new AnalysedInstruction(
                sectionVaBase + (ulong)instruction.Offset,
                instruction,
                label,
                analysedOps,
                instrFixups));
        }

        return result;
    }

    private string? ResolveLabel(int sectionNumber, int offset)
    {
        var section = _orderedSections[sectionNumber - 1];
        var va = _info.ImageBase + section.VirtualAddress + (uint)offset;
        return _labelByVa.GetValueOrDefault(va);
    }

    private IatFixupSite? FindIatFixupForOperand(ManagedOperand op)
    {
        var value = OperandValue(op);
        if (value is null) return null;

        if (_iatSymbolByVa.TryGetValue(value.Value, out var symbol))
            return new IatFixupSite(symbol);
        if (_iatSymbolByRva.TryGetValue(value.Value, out symbol))
            return new IatFixupSite(symbol);

        return null;
    }

    private static uint? OperandValue(ManagedOperand op) => op switch
    {
        ManagedImmediateOperand
        {
            Signed: false, 
            Value: <= uint.MaxValue
        } imm => (uint)imm.Value,
        ManagedAbsoluteOperand
        {
            Address: <= uint.MaxValue
        } abs => (uint)abs.Address,
        ManagedMemoryOperand mem => MemAddress(mem.Memory.RawText),
        _ => null
    };

    private static uint? MemAddress(string memText)
    {
        if (string.IsNullOrEmpty(memText)) return null;
        var m = Regex.Match(memText, "0x([0-9A-Fa-f]+)");

        if (m.Success && uint.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, null, out var v))
            return v;

        m = Regex.Match(memText, @"\b(\d{6,})\b");
        if (m.Success && uint.TryParse(m.Groups[1].Value, out var v2))
            return v2;

        return null;
    }

    /// <summary>
    ///     Resolves a structured memory reference to an absolute VA using the
    ///     instruction's section base. Handles RIP-relative (Base = "RIP") and
    ///     absolute ([disp32]) forms; anything else (base/index) returns null.
    /// </summary>
    private static uint? ResolveMemoryVa(
        uint sectionVaBase, ManagedInstructionDescriptor instr, ManagedMemoryReference mem)
    {
        if (!string.IsNullOrEmpty(mem.Base) &&
            mem.Base.Equals("RIP", StringComparison.OrdinalIgnoreCase))
        {
            var rip = sectionVaBase + (uint)(instr.Offset + instr.Length);
            return unchecked(rip + (uint)mem.Displacement);
        }

        if (string.IsNullOrEmpty(mem.Base) && string.IsNullOrEmpty(mem.Index))
            return unchecked((uint)mem.Displacement);

        return null;
    }

    private string FormatOperandWithSubstitution(
        ManagedInstructionDescriptor instr,
        ManagedOperand op,
        IatFixupSite? fixup,
        uint sectionVaBase)
    {
        // 1. IAT fixup
        if (fixup is not null)
        {
            return op switch
            {
                ManagedImmediateOperand => fixup.Symbol,
                ManagedAbsoluteOperand => $"[{fixup.Symbol}]",
                ManagedMemoryOperand mem => ReplaceMemDisplacement(mem.Memory.RawText, fixup.Symbol),
                _ => FormatOperandPlain(instr, op, _targetArchitecture),
            };
        }

        // 2. Memory cell resolution (IAT / pointer / relocated), incl. RIP-relative
        if (op is ManagedMemoryOperand memOp)
        {
            var addr = ResolveMemoryVa(sectionVaBase, instr, memOp.Memory);
            if (addr is not null)
            {
                var cell = ResolveMemoryCell(addr.Value);
                if (cell is not null)
                    return $"[{cell}]";
            }
        }

        // 3. Branch/call target: Rel or Imm on control-transfer instruction
        // then resolve via Targets to a local/export label.
        // This is the KEY FIX: previously only Imm was checked, so
        // E8/E9/7x/0F8x call/jmp targets showed raw hex.
        if (instr.Targets.Length == 1
            && instr.Targets[0] is ManagedDirectTarget dt
            && op is ManagedRelativeOperand or ManagedImmediateOperand)
        {
            var targetOff = unchecked((int)dt.Address);
            if (targetOff >= 0)
            {
                var targetVa = sectionVaBase + (uint)targetOff;
                if (_labelByVa.TryGetValue(targetVa, out var lbl)) return lbl;
                if (IsInsideImage(targetVa)) return $"{LabelPrefix}_{targetVa:X8}";
            }
        }

        // 4. Immediate as absolute VA (data address load: mov eax, 0x403040)
        if (op is ManagedImmediateOperand { Signed: false } imm && imm.Value <= uint.MaxValue)
        {
            var va = (uint)imm.Value;
            var resolved = LabelForVa(va);
            if (resolved is not null) return resolved;

            // 5. Section-relative interpretation as fallback heuristic
            // (rare; covers odd encodings where an Imm holds a section offset)
            if (IsBranchOrCall(instr))
            {
                var asVa = sectionVaBase + va;
                resolved = LabelForVa(asVa);
                if (resolved is not null) return resolved;
            }
        }

        return FormatOperandPlain(instr, op, _targetArchitecture);
    }

    private string? LabelForVa(uint va)
    {
        if (_labelByVa.TryGetValue(va, out var lbl)) return lbl;
        if (_stringAt.TryGetValue(va, out _)) return $"str_{va:X8}";
        if (!IsInsideImage(va)) return null;
        return $"{LabelPrefix}_{va:X8}";
    }

    private static string FormatOperandPlain(
        ManagedInstructionDescriptor instr, ManagedOperand op, IsaType arch) =>
        OperandFormatting.FormatOperand(arch, instr.Offset, op);

    private static string ReplaceMemDisplacement(string memText, string symbol)
    {
        var plus = memText.LastIndexOf('+');
        var minus = memText.LastIndexOf('-');
        var cut = Math.Max(plus, minus);
        if (cut <= 0) return $"[{symbol}]";
        return memText[..cut] + symbol + memText[cut..];
    }

    private void RenderSection(int sectionNumber, PeSection section, byte[] bytes,
        IReadOnlyList<AnalysedInstruction> analysed)
    {
        var sb = new StringBuilder();
        var labelCount = analysed.Count(a => a.Label is not null);

        sb.AppendLine(";");
        sb.AppendLine($";         Section#{sectionNumber} ({SectionName(section)})");
        sb.AppendLine("; Mode:        32-bit");
        sb.AppendLine($"; Reachable:   {analysed.Count} instructions / {labelCount} labels");
        sb.AppendLine(";");

        var cover = 0;
        foreach (var analysedInstruction in analysed)
        {
            var instr = analysedInstruction.Instr;
            if (instr.Offset < cover) continue;

            // "Paddings" between previous reachable block and this one will be marked raw data.
            // Think coffeelake, think again
            if (instr.Offset > cover)
                RenderDataRange(sb, sectionNumber, bytes, cover, instr.Offset - cover);

            if (analysedInstruction.Label is not null)
                sb.AppendLine($"{analysedInstruction.Label}:");

            var operandText = string.Join(", ", analysedInstruction.Operands
                .Select(o => o.Text).Where(t => t.Length > 0));
            var fullText = operandText.Length > 0
                ? $"{instr.Mnemonic} {operandText}"
                : instr.Mnemonic;
            var bytesStr = BitConverter.ToString(instr.Bytes).Replace("-", " ");

            var xrefComment = analysedInstruction.AllFixups.Count > 0
                ? " xref: " + string.Join(", ", analysedInstruction.AllFixups.Select(f => f.Symbol))
                : string.Empty;

            var suffixComment = !string.IsNullOrEmpty(instr.Comment) ? instr.Comment : string.Empty;

            sb.AppendLine(
                $"\t{fullText,-30} ; {sectionNumber}:0x{instr.Offset:X4} {bytesStr}{suffixComment}{xrefComment}");

            if (instr.Flow == ManagedFlowControl.Return)
                sb.AppendLine($"; {analysedInstruction.Label} returned a flow control");
            else if (instr.Flow == ManagedFlowControl.Trap)
            {
                if (instr.Mnemonic.Contains("HLT", StringComparison.OrdinalIgnoreCase))
                    sb.AppendLine("; System Halted");
                else
                    sb.AppendLine("; Terminated");
            }

            cover = instr.Offset + instr.Length;
        }

        if (cover < bytes.Length)
            RenderDataRange(sb, sectionNumber, bytes, cover, bytes.Length - cover);

        _results.Add(sb.ToString());
    }

    private static string SectionName(PeSection section)
    {
        return new string(section.Name).TrimEnd('\0');
    }

    private void DumpSectionStrings(int sectionNumber, byte[] bytes)
    {
        if (!DumpStrings) return;
        var strings = CollectAsciiStrings(bytes, MinStringLength);
        if (strings.Count == 0) return;

        _results.Add(string.Empty);
        _results.Add($"; --- ASCII strings of Section#{sectionNumber} ({strings.Count}) ---");
        foreach (var (offset, text) in strings)
        {
            var safe = text.Replace("\"", "\\\"");
            _results.Add($"\tDB \"{safe}\",".PadRight(42) +
                         $" ; {sectionNumber}:0x{offset:X4} len={text.Length} bytes");
        }
    }

    private static List<(int offset, string text)> CollectAsciiStrings(byte[] bytes, int minLength)
    {
        var result = new List<(int offset, string text)>();
        var i = 0;
        while (i < bytes.Length)
        {
            if (bytes[i] >= 32 && bytes[i] < 127)
            {
                var start = i;
                while (i < bytes.Length && bytes[i] >= 32 && bytes[i] < 127) i++;
                if (i - start >= minLength)
                    result.Add((start, Encoding.ASCII.GetString(bytes, start, i - start)));
            }
            else
            {
                i++;
            }
        }

        return result;
    }

    private static void RenderDataRange(StringBuilder sb, int sectionNumber, byte[] bytes, int offset, int length)
    {
        const int zeroThreshold = 4;
        const int bytesPerLine = 16;
        const int maxLines = 16;

        var mutableI = offset;
        var limit = offset + length;
        var linesLeft = maxLines;

        while (mutableI < limit && linesLeft > 0)
        {
            var runStart = mutableI;
            var runByte = bytes[mutableI];
            while (mutableI < limit && bytes[mutableI] == runByte) mutableI++;
            var runLength = mutableI - runStart;

            if (runByte == 0 && runLength >= zeroThreshold)
            {
                sb.AppendLine($"\tDB {runLength} DUP (0x00),".PadRight(30) +
                              $" ; {sectionNumber}:0x{runStart:X4} padding");
                continue;
            }

            var pos = runStart;
            while (pos < mutableI && linesLeft > 0)
            {
                var take = Math.Min(bytesPerLine, mutableI - pos);
                var payload = string.Join(", ", bytes[pos..(pos + take)].Select(b => $"0x{b:X2}"));
                sb.AppendLine($"\tDB {payload},".PadRight(30) + $" ; {sectionNumber}:0x{pos:X4} data");
                pos += take;
                linesLeft--;
            }
        }

        if (mutableI < limit)
            sb.AppendLine($"; {sectionNumber}:0x{mutableI:X4} {limit - mutableI} more byte(s) of data (omitted)");
    }

    internal sealed class IatFixupSite(string symbol)
    {
        public readonly string Symbol = symbol;
    }

    internal sealed record AnalysedOperand(string Text);

    internal sealed record AnalysedInstruction(
        ulong VirtualAddress,
        ManagedInstructionDescriptor Instr,
        string? Label,
        IReadOnlyList<AnalysedOperand> Operands,
        IReadOnlyList<IatFixupSite> AllFixups);

    /// <summary>
    ///     Intermediate review of pass #1
    /// </summary>
    public sealed record DecodedSection(
        int Number,
        PeSection Section,
        byte[] Bytes,
        IReadOnlyList<ManagedInstructionDescriptor>? Instructions,
        SortedSet<int>? EntryPoints,
        string? Error = null);
}
