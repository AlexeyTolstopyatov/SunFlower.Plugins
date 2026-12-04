// CoffeeLake (C) 2026-*
// 
// The FlowTarget.cs represents <what?>
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com

namespace SunFlower.Ne.Models;

public enum FlowTargetKind
{
    Direct,
    Register,
    Memory,
    JumpTable,
    FarAddress,
}

/// <summary>
/// Flattened representation of a control-flow target.
/// Only the field matching <see cref="Kind"/> is meaningful.
/// </summary>
public sealed class FlowTarget
{
    public FlowTargetKind Kind { get; init; }

    /// <summary>Valid when Kind == Direct, or the offset part of FarAddress.</summary>
    public int Offset { get; init; }

    /// <summary>Valid when Kind == FarAddress.</summary>
    public ushort Segment { get; init; }

    /// <summary>Valid when Kind == Register.</summary>
    public string? RegisterName { get; init; }

    /// <summary>Valid when Kind == Memory.</summary>
    public string? MemoryText { get; init; }

    /// <summary>Valid when Kind == JumpTable. Null = unknown table address.</summary>
    public ulong? TableAddress { get; init; }
}