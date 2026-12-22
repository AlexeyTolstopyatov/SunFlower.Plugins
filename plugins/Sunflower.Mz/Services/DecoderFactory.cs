//
// CoffeeLake (C) 2026-*
// 
// The DecoderFactory.cs represents disassembler factory method 
// for various instructions sets for PC/MS-DOS relocatable executable programs 
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com
//

using Sunflower.Dasm;
using Sunflower.Dasm.Managed;

namespace Sunflower.Mz.Services;

/// <summary>
/// Disassembler factory for PC/MS-DOS relocatable executables (MZ) and .COM programs.
/// Uses the public Managed disassembler API (Sunflower.Dasm.FlowerDasmFactory),
/// mirroring the approach used by the Sunflower.Elf plugin.
/// </summary>
public class DecoderFactory(IsaType mode)
{
    private readonly List<string> _results = [];
    public const string MainProcedureLabel = "main:";
    private string OpcodeMapPath => Path.Combine(AppContext.BaseDirectory, "Intel", "opcodes286.json");
    private string InterruptMapPath => Path.Combine(AppContext.BaseDirectory, "Interrupt", "dos.json");
    /// <summary>
    /// Applies to the .COM programs. Usually used memory model was tiny
    /// That's why all image could be disassembled
    /// </summary>
    private void DecodeCom(ref string path)
    {
        // MS-DOS command always starts from zero.
        // If you expect to see something about PSP -> think different
        // File image contains raw bytes without any metadata like relocatable programs.
        // Just from the OS memory side -> When, MS-DOS tries to load DOS command -> organizes special padding (255 bytes)
        //
        // But from the side of file -> there's nothing the same.
        // Command file may contain x86 conditional jump to the entry point
        // And I'm expecting for this now. I specially tell you that zero file offset contains
        // near jump to the entry point. Or special commands block and further jump.
        var svc = MzDecoderService.ForCom(path, IsaType.I186, OpcodeMapPath, InterruptMapPath);
        _results.AddRange(svc.Analyse());
    }

    /// <summary>
    /// Applies for real-mode DOS executables
    /// </summary>
    /// <param name="path">image/program path</param>
    /// <param name="manager">program details</param>
    private void DecodePages(ref string path, ref MzDumpManager manager)
    {
        // Use the plugin architecture (mode) instead of hardcoded ProcessorMode.I186.
        // Previously any MZ-EXE was disassembled in 80186 mode, ignoring the IFlower
        // architecture setting (e.g. I286).
        var svc = MzDecoderService.ForMz(path, manager, mode, OpcodeMapPath, InterruptMapPath);
        _results.AddRange(svc.Analyse());
    }

    private void DecodeDosStub(ref string path, int start, long end)
    {
        _results.AddRange([
            $"; Sunflower.MZ.dll for protected-mode executable (at {DateTime.UtcNow})",
            $"; [{path}]", 
            "; The DOS stub program ", 
            $"; Disassembled for {mode} including MS-DOS interrupt vectors",
            "; Connected external resources:",
            ";     - Interrupts: dos.json",
            "",
            MainProcedureLabel
        ]);
        
        using var fileStream = File.OpenRead(path);
        var dosStubBytes = new byte[Math.Abs(end - start)];
        
        fileStream.Position = start;
        fileStream.ReadExactly(dosStubBytes, 0, dosStubBytes.Length);

        Decode(dosStubBytes, [0]);
    }

    private void Decode(byte[] imageBytes, int[] entryPoints)
    {
        #if DEBUG
        Console.WriteLine($"-> {OpcodeMapPath}    [Exists]={File.Exists(OpcodeMapPath)}");
        Console.WriteLine($"-> {InterruptMapPath} [Exists]={File.Exists(InterruptMapPath)}");
        #endif
        
        var instructions = FlowerDasmFactory.RunRecursiveWith(
            OpcodeMapPath, InterruptMapPath, mode, entryPoints, imageBytes);
        
        if (instructions is null)
            return;

        foreach (var instruction in instructions)
        {
            var operandText = string.Join(", ", instruction.Operands
                .Select(o => FormatOperandPlain(instruction, o))
                .Where(t => t.Length > 0));

            var fullText = operandText.Length > 0
                ? $"{instruction.Mnemonic} {operandText}"
                : instruction.Mnemonic;

            var bytesStr = BitConverter.ToString(instruction.Bytes).Replace("-", " ");
            
            var suffixComment = !string.IsNullOrEmpty(instruction.Comment)
                ? instruction.Comment
                : string.Empty;

            _results.Add(
                $"\t{fullText,-30} ; 0x{instruction.Offset:X4} {bytesStr}{suffixComment}");
        }
    }
    private string FormatOperandPlain(
        ManagedInstructionDescriptor instr,
        ManagedOperand op) =>
        OperandFormatting.FormatOperand(mode, instr.Offset, op);
    
    public string[] Decode(string path)
    {
        // If manger throws exception -> there's nothing to do. Data is missing
        if (string.Equals(Path.GetExtension(path), ".COM",  StringComparison.OrdinalIgnoreCase))
        {
            DecodeCom(ref path);
            // Save changes, exit
            
            // Status.Results.Add(new FlowerSeedResult(FlowerSeedEntryType.Strings, _results));
            // Status.IsEnabled = true;
            return _results.ToArray();
        }
        try
        {
            var manager = new MzDumpManager(path);
            // Given DOS 2.0 stub and protected-mode executable.
            // Trim the DOS stub (CS:IP doesn't need for this) and disassemble given bytes block
            // There's many reasons to think "what is actually might be a DOS stub entry offset?"
            // 
            // But traditionally, exists two conditions:
            //      1) e_lfarlc sets to 0x40. (Actually since the 0x40 starts DOS stub instead of relocations table)
            //      2) e_lfanew not zero. (Sets to protected-mode executable header)
            // New executables made by Microsoft LINK.EXE are ignoring the half of conditions. (!!!)
            if (manager.Header.e_lfanew != 0 && manager.Header.e_lfarlc == 0x40)
            {
                DecodeDosStub(ref path, manager.Header.e_lfarlc, manager.Header.e_lfanew);
                // Out of condition block instructions will be invalid for given DOS stub.
                // Usually it doesn't have any FAR pointers and executes as a compatible module
                // by special algorithm
                return _results.ToArray();
            }
            // The earlier MZ-style EXE, like COM, also is loaded on top of a PSP.
            // The gap between COM and EXE can be bridged by making the entry point CS:IP = fff0:0100,
            // which 16-bit math treats as -10:0100. Then fff0:0000 is the location of the PSP,
            // while the logical address for the entry point (S0+fff0):0100, after relocation goes to the same physical
            // address as does the logical address (S0+0000):0000 of the top of the program image.
            // Given DOS program. CS:IP defined. Decode code segment starting from entry point
            DecodePages(ref path, ref manager);
        }
        catch
        {
            // ignored
        }

        return _results.ToArray();
    }

    /// <summary>
    ///     Code-byte ranges (file offsets) for the [FlowerTarget.Highlight] overlay.
    ///     Mirrors <see cref="Decode"/> but returns raw instruction ranges instead of text.
    /// </summary>
    public IReadOnlyList<(ulong FileOffset, ulong Length)> DecodeRanges(string path)
    {
        var ranges = new List<(ulong, ulong)>();

        if (string.Equals(Path.GetExtension(path), ".COM", StringComparison.OrdinalIgnoreCase))
        {
            var com = MzDecoderService.ForCom(path, IsaType.I186, OpcodeMapPath, InterruptMapPath);
            ranges.AddRange(com.AnalyseCodeRanges());
            return ranges;
        }

        try
        {
            var manager = new MzDumpManager(path);

            if (manager.Header.e_lfanew != 0 && manager.Header.e_lfarlc == 0x40)
            {
                // DOS stub of a protected-mode image: decode only the stub, rebased.
                using var fs = File.OpenRead(path);
                var start = (int)manager.Header.e_lfarlc;
                var length = (int)(manager.Header.e_lfanew - manager.Header.e_lfarlc);
                if (length > 0 && start >= 0)
                {
                    var stub = new byte[length];
                    fs.Position = start;
                    fs.ReadExactly(stub, 0, length);

                    var instructions = FlowerDasmFactory.RunRecursiveWith(
                        OpcodeMapPath, InterruptMapPath, mode, [0], stub);
                    if (instructions is not null)
                        foreach (var instr in instructions)
                            ranges.Add(((ulong)(start + instr.Offset), (ulong)instr.Length));
                }

                return ranges;
            }

            var svc = MzDecoderService.ForMz(path, manager, mode, OpcodeMapPath, InterruptMapPath);
            ranges.AddRange(svc.AnalyseCodeRanges());
        }
        catch
        {
            // ignored, mirrors Decode()
        }

        return ranges;
    }
}
