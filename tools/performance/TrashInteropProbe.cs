// Owned standalone x86 ABI/recovery probe; link WindowsTrash.cs when publishing.
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Reloaded.Mod.Launcher.Lib.Utility;
internal static class Program
{
    [STAThread]
    static int Main()
    {
        var root=Path.Combine(Path.GetTempPath(), "reloaded-x86-trash-"+Guid.NewGuid().ToString("N"));
        var original=Path.Combine(root,"café 空 # owned");Directory.CreateDirectory(original);
        File.WriteAllText(Path.Combine(original,"payload"),"recoverable-owned-fixture");
        try
        {
            if(RuntimeInformation.ProcessArchitecture!=Architecture.X86)throw new Exception("This probe must run as an x86 process");
            if(Marshal.SizeOf<WindowsTrash.Operation32>()!=30||Marshal.SizeOf<WindowsTrash.Operation64>()!=56)throw new Exception("ABI size mismatch");
            WindowsTrash.Move(original);
            if(Directory.Exists(original))throw new Exception("Folder was not recycled");
            var recycle=Path.Combine(Path.GetPathRoot(original)!,"$Recycle.Bin",WindowsIdentity.GetCurrent().User!.Value);
            string? metadata=null;
            foreach(var candidate in Directory.EnumerateFiles(recycle,"$I*"))
            {
                // Another recycle entry can vanish or be locked while enumerating; skip it and keep looking.
                byte[] bytes;
                try{bytes=File.ReadAllBytes(candidate);}catch(IOException){continue;}catch(UnauthorizedAccessException){continue;}
                if(bytes.Length<28)continue;
                int offset=BitConverter.ToInt64(bytes,0)==2?28:24;
                if(string.Equals(Encoding.Unicode.GetString(bytes,offset,bytes.Length-offset).TrimEnd('\0'),original,StringComparison.OrdinalIgnoreCase)){metadata=candidate;break;}
            }
            if(metadata==null)throw new Exception("Owned recycle metadata not found");
            var payload=Path.Combine(recycle,"$R"+Path.GetFileName(metadata)[2..]);
            if(File.ReadAllText(Path.Combine(payload,"payload"))!="recoverable-owned-fixture")throw new Exception("Payload mismatch");
            Directory.Move(payload,original);File.Delete(metadata);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{architecture=RuntimeInformation.ProcessArchitecture.ToString(),unicodeRestored=true,size32=Marshal.SizeOf<WindowsTrash.Operation32>(),size64=Marshal.SizeOf<WindowsTrash.Operation64>()}));return 0;
        }
        finally {if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
