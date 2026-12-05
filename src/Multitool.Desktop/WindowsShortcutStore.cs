using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Multitool.Engine;

namespace Multitool.Desktop;

/// <summary>
/// Start menu shortcuts written with the shell's own link object, so Windows reads them exactly as it
/// reads any other. Source-generated COM, which trimming and NativeAOT keep.
/// </summary>
internal sealed partial class WindowsShortcutStore : IShortcutStore
{
    private static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046");
    private static readonly StrategyBasedComWrappers Wrappers = new();
    private const uint MultiThreaded = 0x0;
    private const uint InProcessServer = 0x1;
    private const int ChangedMode = unchecked((int)0x80010106);

    public bool Exists(string path) => File.Exists(path);

    public void Write(ShortcutSpec shortcut)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcut.Path)!);
        var initialized = CoInitializeEx(0, MultiThreaded);
        try
        {
            Marshal.ThrowExceptionForHR(CoCreateInstance(ShellLinkClass, 0, InProcessServer, typeof(IShellLinkW).GUID, out var pointer));
            try
            {
                var link = (IShellLinkW)Wrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
                try
                {
                    link.SetPath(shortcut.Target);
                    link.SetWorkingDirectory(shortcut.WorkingDirectory);
                    link.SetDescription(shortcut.Description.Length < 260 ? shortcut.Description : shortcut.Description[..259]);
                    link.SetIconLocation(shortcut.Target, 0);

                    // Written beside the target name and moved into place, so the Start menu never shows a half-written link.
                    var temporary = shortcut.Path + ".tmp.lnk";
                    ((IPersistFile)link).Save(temporary, true);
                    File.Move(temporary, shortcut.Path, overwrite: true);
                }
                finally
                {
                    ((ComObject)(object)link).FinalRelease();
                }
            }
            finally
            {
                Marshal.Release(pointer);
            }
        }
        finally
        {
            if (initialized != ChangedMode)
                CoUninitialize();
        }
    }

    public void Delete(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint concurrency);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("000214F9-0000-0000-C000-000000000046")]
internal partial interface IShellLinkW
{
    // Every method in vtable order; only the setters are called.
    void GetPath(nint file, int length, nint data, uint flags);
    void GetIDList(out nint list);
    void SetIDList(nint list);
    void GetDescription(nint name, int length);
    void SetDescription(string name);
    void GetWorkingDirectory(nint directory, int length);
    void SetWorkingDirectory(string directory);
    void GetArguments(nint arguments, int length);
    void SetArguments(string arguments);
    void GetHotkey(out ushort hotkey);
    void SetHotkey(ushort hotkey);
    void GetShowCmd(out int command);
    void SetShowCmd(int command);
    void GetIconLocation(nint path, int length, out int index);
    void SetIconLocation(string path, int index);
    void SetRelativePath(string path, uint reserved);
    void Resolve(nint window, uint flags);
    void SetPath(string file);
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("0000010b-0000-0000-C000-000000000046")]
internal partial interface IPersistFile
{
    void GetClassID(out Guid classId);

    [PreserveSig]
    int IsDirty();

    void Load(string fileName, uint mode);
    void Save(string fileName, [MarshalAs(UnmanagedType.Bool)] bool remember);
    void SaveCompleted(string fileName);
    void GetCurFile(out nint fileName);
}
