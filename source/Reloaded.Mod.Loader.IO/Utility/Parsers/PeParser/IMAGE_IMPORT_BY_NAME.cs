namespace Reloaded.Mod.Loader.IO.Utility.Parsers.PeParser;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct IMAGE_IMPORT_BY_NAME
{
    public short Hint;
    public fixed byte NameBytes[1];

    /// <summary>
    /// The null terminated name that follows <see cref="Hint"/> in the image.
    /// Only valid when this struct is accessed in place through a pointer into the image; a copy of the struct holds
    /// only the first byte of the name, so reading it would run past the copy.
    /// </summary>
    public string Name
    {
        get
        {
            fixed (byte* pNameBytes = NameBytes)
                return new string((sbyte*)pNameBytes);
        }
    }
}