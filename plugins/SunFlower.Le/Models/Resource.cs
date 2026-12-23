// CoffeeLake (C) 2026-*
// 
// The Resource.cs represents <what?>
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com

using Sunflower.Le.Headers;

namespace Sunflower.Le.Models;

public class Resource(ResourceHeader header, long offset, string description)
{
    public ResourceType TypeId { get; } = header.Type;
    public ushort NameId { get; } = header.Name;
    public uint Size { get; } = header.Size;
    public ushort ObjectNumber { get; } = header.ObjectNumber;
    public uint Offset { get; } = header.Offset;

    public long FileOffset { get; } = offset;
    public string TypeDescription { get; } = description;
}