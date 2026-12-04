
using Sunflower.Dasm;
using Sunflower.Dasm.Managed;

namespace Sunflower.Graphix;
public sealed record FunctionSlice
{
    /// <summary>Absolute VA of the section (imageBase + section.VirtualAddress).</summary>
    public required ulong SectionVa { get; init; }

    public required IReadOnlyList<ManagedInstructionDescriptor> Instructions { get; init; }
}

public sealed class FlowGraphOptions
{
    /// <summary>Image base for VA calculations.</summary>
    public required ulong ImageBase { get; init; }

    /// <summary>Image end (ImageBase + SizeOfImage). Used only to classify
    /// "inside image but undecoded" vs "outside image" for external targets.</summary>
    public ulong ImageEnd { get; init; }

    /// <summary>Per-section decoded slices. Order matters: earlier slices win
    /// on VA collisions (which should not happen for well-formed images).</summary>
    public required IReadOnlyList<FunctionSlice> Slices { get; init; }

    /// <summary>Known function entry VAs (EP, exports, symbols). Additional
    /// call/branch targets are discovered automatically.</summary>
    public IReadOnlySet<ulong>? FunctionSeeds { get; init; }

    /// <summary>External procedure address (IAT/GOT slot VA) -> display name.
    /// Calls to these VAs render as edges to nodes in the "Imports" group.</summary>
    public IReadOnlyDictionary<ulong, string>? Imports { get; init; }

    /// <summary>Display names per VA. Overrides auto-generated
    /// "sub_"/"loc_"/"bb_" labels.</summary>
    public IReadOnlyDictionary<ulong, string>? Names { get; init; }

    /// <summary>Optional resolver for indirect targets (RegisterValue/MemoryValue).
    /// Return the target VA if resolvable, otherwise null.</summary>
    public Func<ManagedTargetReference, ulong?>? ResolveIndirectTarget { get; init; }

    /// <summary>Instruction text formatter. Default = mnemonic + formatted operands
    /// via <see cref="FormatOperand"/>.</summary>
    /// <summary>
    ///     Instruction text formatter. Called with absolute VA so the plugin
    ///     can look up analyzed text
    ///     Return null to fall back to the default formatter.
    /// </summary>
    public Func<ulong, ManagedInstructionDescriptor, string?>? FormatInstruction { get; init; }

    /// <summary>Architecture for default operand formatting.</summary>
    public IsaType Architecture { get; init; } = IsaType.I386;
}