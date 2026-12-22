// CoffeeLake (C) 2026-*
//
// PE i386/amd64 bridge over Sunflower.Dasm.
// Uses the public FlowerDasmFactory API instead of the internal Intel backend.
// Mirrors Sunflower.Le.Services.DecoderBridge but stays inside the PE plugin
// so the PE decoder does not pull the whole LE/LX stack.

using Sunflower.Dasm;
using Sunflower.Dasm.Managed;

namespace Sunflower.Pe.Services;

using DecodeResult = (IReadOnlyList<ManagedInstructionDescriptor> instrs, byte[] status, SortedSet<int> entries);

public static class PeDecoderBridge
{
    private static DecodeResult Decode32(byte[] bytes, int[] entries)
    {
        var opcodeMap = Path.Combine(AppContext.BaseDirectory, "Intel", "opcodes386.json");
        var dosApi = Path.Combine(AppContext.BaseDirectory, "Interrupt", "dos.json");

        var list = FlowerDasmFactory.RunRecursiveWith(opcodeMap, dosApi, IsaType.I686Protected, entries, bytes);
        var entriesSet = new SortedSet<int>(list
            .SelectMany(i => i.Targets.OfType<ManagedDirectTarget>())
            .Select(t => (int)t.Address));
        return (list, [], entriesSet);
    }

    private static DecodeResult Decode64(byte[] bytes, int[] entries)
    {
        var opcodeMap = Path.Combine(AppContext.BaseDirectory, "Intel", "opcodes8664.json");
        var dosApi = Path.Combine(AppContext.BaseDirectory, "Interrupt", "dos.json");

        var list = FlowerDasmFactory.RunRecursiveWith(opcodeMap, dosApi, IsaType.Amd64, entries, bytes);
        var entriesSet = new SortedSet<int>(list
            .SelectMany(i => i.Targets.OfType<ManagedDirectTarget>())
            .Select(t => (int)t.Address));
        return (list, [], entriesSet);
    }

    /// <summary>
    /// Calls various Sunflower.Dasm API depending on given architecture
    /// </summary>
    /// <param name="bytes">Bytes selection which will be decoded</param>
    /// <param name="entries">Possible offsets which will be accepted as entry points</param>
    /// <param name="is64Bit">Target mode selector</param>
    public static DecodeResult Decode(byte[] bytes, int[] entries, bool is64Bit) =>
        is64Bit ? Decode64(bytes, entries) : Decode32(bytes, entries);
}
