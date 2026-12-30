using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace DreamAssistant.Core;

public static class UpdatePackage
{
    public const string Folder="造梦行囊_功能补齐开发版/";
    public const string Exe="造梦行囊.exe";
    private static readonly string[] Required=[Exe,"造梦行囊.dll","DreamAssistant.Core.dll","造梦行囊.runtimeconfig.json",
        "造梦行囊.deps.json","backend/runtime/python.exe","backend/official_game_backend.py"];
    private static readonly HashSet<string> Top=new(Required.Concat([
        "DreamAssistant.Core.deps.json","WinRT.Runtime.dll","Microsoft.Windows.SDK.NET.dll",
        "Microsoft.Web.WebView2.Core.dll","Microsoft.Web.WebView2.WinForms.dll","Microsoft.Web.WebView2.Wpf.dll",
        "使用说明.txt","本轮交付与差异.md","update-repository.txt"]));

    private static string Relative(ZipArchiveEntry entry)
    {
        string name=entry.FullName;
        if(!name.StartsWith(Folder,StringComparison.Ordinal) || name.Length>240 ||
            ((entry.ExternalAttributes>>16)&0xf000)==0xa000 || (entry.ExternalAttributes&1024)!=0)
            throw new InvalidDataException("更新包目录或链接不受支持。");
        string rel=name[Folder.Length..];
        var parts=rel.Split('/');
        if(parts.Any(s=>s.Length==0 || s.StartsWith('.') || s.EndsWith('.') || s.Trim()!=s ||
            s.Any(c=>char.IsControl(c) || "\\:*?\"<>|".Contains(c)) ||
            System.Text.RegularExpressions.Regex.IsMatch(s,@"(?i)^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\.|$)")) ||
            !(parts.Length==1?Top.Contains(rel):parts[0] is "backend" or "runtimes" or "ThirdPartyNotices" or "对照表"))
            throw new InvalidDataException("更新包包含非程序文件或不安全的路径。");
        return rel;
    }

    public static List<string> Extract(string archive,string expectedHash,Version expectedVersion,string staging)
    {
        using var file=File.OpenRead(archive);
        if(expectedVersion<=ReleaseUpdate.Current || file.Length>ReleaseUpdate.MaxSize ||
            Convert.ToHexString(SHA256.HashData(file))!=expectedHash)
            throw new InvalidDataException("更新包已变化或版本无效。");
        file.Position=0;
        using var zip=new ZipArchive(file,ZipArchiveMode.Read);
        if(zip.Entries.Count is 0 or >1500)throw new InvalidDataException("更新包文件数量异常。");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach(var entry in zip.Entries)
        {
            if(!names.Add(Relative(entry)) || entry.Length>ReleaseUpdate.MaxSize || (total+=entry.Length)>400L*1024*1024)
                throw new InvalidDataException("更新包有重复文件或解压大小超限。");
        }
        if(!Required.All(names.Contains))throw new InvalidDataException("更新包缺少启动程序或运行库。");
        if(Directory.Exists(staging) || File.Exists(staging))throw new IOException("临时目录已存在。");
        Directory.CreateDirectory(staging);
        var buffer=new byte[65536];
        foreach(var entry in zip.Entries)
        {
            string path=Path.Combine(staging,Relative(entry));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input=entry.Open();
            using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            int n;
            while((n=input.Read(buffer))!=0)
            {
                if(output.Length+n>entry.Length)throw new InvalidDataException("解压大小不符。");
                output.Write(buffer,0,n);
            }
            if(output.Length!=entry.Length)throw new InvalidDataException("解压文件不完整。");
        }
        foreach(var dll in new[]{"造梦行囊.dll","DreamAssistant.Core.dll"})
            if(AssemblyName.GetAssemblyName(Path.Combine(staging,dll)).Version?.ToString(3)!=expectedVersion.ToString())
                throw new InvalidDataException("程序版本与 GitHub 标签不一致。");
        return names.OrderBy(n=>n==Exe?1:0).ToList();
    }

    private static string Destination(string root,string rel)
    {
        if (string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel) || rel.Contains('\\') || rel.Contains(':') ||
            rel.Split('/').Any(p => p.Length==0 || p.StartsWith('.') || p.EndsWith('.') || p.Trim()!=p))
            throw new InvalidDataException("更新文件路径无效。");
        string path=Path.GetFullPath(root);
        if(new DirectoryInfo(path).LinkTarget!=null ||
            Directory.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("程序目录含链接，无法安全更新。");
        foreach(string part in rel.Split('/'))
        {
            path=Path.Combine(path,part);
            if(new FileInfo(path).LinkTarget!=null || new DirectoryInfo(path).LinkTarget!=null ||
                (File.Exists(path)||Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("程序目录含链接，无法安全更新。");
        }
        return path;
    }

    // Six tables were renamed after v0.77.0. Require both published byte sequences:
    // never remove a personalized sheet or a sheet without its verified successor.
    private static readonly (string Old, string Hash, string New, string NewHash)[] ReplacedReports =
    [
        ("日常75字段对照", "547F34650BDC2992A6CCBE46B0763965FC08A405B33CBE60F30569737E8E730F",
         "日常76字段对照", "3F888DECF76DAED087FC40FC1318DDD15F2D435D348D46AD05670DE7A1468B2F"),
        ("主线65关核对", "D4FFA5828E170D57199E6071EE3122F4A59D47F82DF035BBA83A473DF5C35D6F",
         "主线66关核对", "C37A67AF8A76171DE8BF09EE400BEF926D8473FFBEF20D38ED5E39CA11189A10"),
        ("176项任务奖励对照", "9C746F81BE71E378FC0AFBBE68F8162ACE6EC6600E0DC73D3C9372422AF9C374",
         "179项任务奖励对照", "D4338289BF41E7EDE49D1C0DB658555EBE2217CB30EC06DD6512C3BCB668BCFD"),
        ("177项任务奖励对照", "D7096CA6E48B9AB0F4D5A7FBA57C535A180E43406617EC11B5D6169ECDAE1A31",
         "179项任务奖励对照", "D4338289BF41E7EDE49D1C0DB658555EBE2217CB30EC06DD6512C3BCB668BCFD"),
        ("商城96档商品核对", "0CD7F654214177751B3D60529612E6DE693886E820BC9CA978FDE09BFC209A9E",
         "商城97档商品核对", "4CBA87343E231B611F02B223A48C2A4D0CFD23BB49A39A66B9EADCE977E40730"),
        ("189项悬赏奖励对照", "D64D71715285876F6B771CDFF08AA467301E41899E3DBDDFBB5F5254BA30BDAA",
         "193项悬赏奖励对照", "B7ACE8F20B531EADB2A231F18BA9B19A2564A054E23DCDD426F45DD7074B8176"),
        ("功能369项对照", "5F2751A82C00B6B8C3F06DD18D8B76199F4A414294EE17FFCC41993069FBC677",
         "功能370项对照", "96124931330B823FB32DB50E40EA57ABFCAADBE59D169E51442A19970D583E02"),
        ("310件打造属性对照", "1F4D2A6F17F56A27B57DDEB56A5AE14954002F7EA11C764E1822C4F4446DD414",
         "317件打造属性对照", "F452AA1B3F60C3D33C701245054F57BBD824E053BC2373DE8C8E2CC0D290CEDF")
    ];

    private static bool MatchesReport(Stream input, string hash) =>
        input.Length is > 0 and < 1024 * 1024 && Convert.ToHexString(SHA256.HashData(input)) == hash;

    // Also runs after a successful first render: the previous installer only
    // knows how to replace files listed in the archive. Manual overlays share this case.
    public static int CleanSupersededReports(string root) => RetireReports(root, null, null, null);

    private static int RetireReports(string root, IReadOnlyList<string>? installed, string? backup,
        List<(string Path, string? Original)>? done)
    {
        int removed=0;
        foreach (var (old, oldHash, current, newHash) in ReplacedReports)
        {
            string oldRel=$"对照表/{old}.csv", newRel=$"对照表/{current}.csv";
            if (installed!=null && (!installed.Contains(newRel) || installed.Contains(oldRel))) continue;
            try
            {
                if (!File.Exists(Path.Combine(root,oldRel))) continue;
                string previous=Destination(root,oldRel), next=Destination(root,newRel);
                if (!File.Exists(next)) continue;
                using var replacement=File.OpenRead(next);
                if (!MatchesReport(replacement,newHash)) continue;
                using var existing=new FileStream(previous,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                if (!MatchesReport(existing,oldHash)) continue;
                if (backup!=null && done!=null)
                {
                    string saved=Destination(backup,oldRel);
                    Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                    File.Move(previous,saved);
                    done.Add((previous,saved));
                }
                else File.Delete(previous);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked, read-only or linked reports are left alone. Never block application startup.
            }
        }
        return removed;
    }

    // Replaced files and verified retired tables share the same rollback ledger.
    public static void ReplaceFiles(string root,string staging,string backup,IReadOnlyList<string> names,Action restart)
    {
        var done=new List<(string Path,string? Original)>();
        try
        {
            foreach(string rel in names)
            {
                string dest=Destination(root,rel);
                if(rel=="update-repository.txt" && File.Exists(dest))continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                string? old=null;
                if(File.Exists(dest))
                {
                    old=Destination(backup,rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                    File.Move(dest,old);
                }
                done.Add((dest,old));
                File.Move(Destination(staging,rel),dest);
            }
            RetireReports(root,names,backup,done);
            restart();
        }
        catch
        {
            bool recovered=true;
            foreach(var (path,old) in done.AsEnumerable().Reverse())
            {
                try
                {
                    if(old!=null)File.Move(old,path,true);
                    else File.Delete(path);
                }
                catch(IOException){recovered=false;}
                catch(UnauthorizedAccessException){recovered=false;}
            }
            if(!recovered)throw new IOException($"回滚未完成，请保留备份目录 {backup}");
            throw;
        }
    }
}
