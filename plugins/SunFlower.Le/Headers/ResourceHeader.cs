// CoffeeLake (C) 2026-*
// 
// The Resources.cs represents <what?>
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com

using System.Runtime.InteropServices;

namespace Sunflower.Le.Headers;

public enum ResourceType : ushort
{
    Pointer = 0x0001,
    Bitmap = 0x0002,
    Menu = 0x0003,
    Dialog = 0x0004,
    String = 0x0005,
    FontDirectory = 0x0006,
    Font = 0x0007,
    AcceleratorTable = 0x0008,
    Data = 0x0009,
    Message = 0x000A, // Culture/.msg file embeddings
    DialogInclude = 0x000B,
    VKeys = 0x000C,
    Keys = 0x000D,
    Chars = 0x000E,
    DisplayInfo = 0x000F,
    FuncKeyArea = 0x0010,
    LongFuncKeyArea = 0x0011,
    HelpTable = 0x0012,
    HelpSubTable = 0x0013,
    DbcsFontDriverDirectory = 0x0014,
    DbcsFontDriver = 0x0015
}
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ResourceHeader
{
    public ResourceType Type;
    public ushort Name;
    public uint Size;
    public ushort ObjectNumber;
    public uint Offset;
}