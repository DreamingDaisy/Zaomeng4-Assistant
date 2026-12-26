using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DreamAssistant.Core;

public sealed record UpdatePreferences(string Repository="",bool Automatic=true)
{
    public static string BuiltIn => Normalize(typeof(UpdatePreferences).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute),false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>()
        .FirstOrDefault(a=>a.Key=="DefaultUpdateSource")?.Value ?? "");
    public static string Normalize(string input)
    {
        string value=input.Trim().TrimEnd('/');
        const string prefix="https://github.com/";
        if(value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))value=value[prefix.Length..];
        if(value.EndsWith(".git",StringComparison.OrdinalIgnoreCase))value=value[..^4];
        if(value.Length==0 && input.Trim().Length==0)return "";
        if(!Regex.IsMatch(value,@"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?/[A-Za-z0-9_.-]{1,100}\z")
            || value.Split('/')[1] is "." or "..")throw new InvalidDataException("请填写 GitHub 用户名/仓库名或对应的 GitHub 仓库网址。");
        return value;
    }

    public static UpdatePreferences Load(string data,string root)
    {
        string path=Path.Combine(data,"updates.json");
        if(File.Exists(path))
        {
            var saved=JsonSerializer.Deserialize<UpdatePreferences>(File.ReadAllText(path));
            if(saved?.Repository==null)throw new InvalidDataException("请重新保存更新来源。");
            return saved with { Repository=saved.Repository=="@default"?BuiltIn:Normalize(saved.Repository) };
        }
        if(BuiltIn!="")return new(BuiltIn);
        string bundled=Path.Combine(root,"update-repository.txt");
        return new(File.Exists(bundled)?Normalize(File.ReadAllText(bundled)):"");
    }

    public void Save(string data)
    {
        Directory.CreateDirectory(data);
        string path=Path.Combine(data,"updates.json");
        var temp=path+"."+Guid.NewGuid().ToString("N");
        File.WriteAllText(temp,JsonSerializer.Serialize(this with {Repository=Repository!="" && Repository==BuiltIn?"@default":Normalize(Repository)}));
        File.Move(temp,path,true);
    }
}

public sealed record ReleaseUpdate(string Repository,Version Version,string Notes,string Sha256,long Size,Uri Asset)
{
    public const string AssetName="Zaomeng-Windows.zip";
    public const long MaxSize=128L*1024*1024;
    public static Uri ReleasePageUri(string repository,Version? version=null)
    {
        string repo=UpdatePreferences.Normalize(repository);
        if(repo=="")throw new InvalidDataException("请先设置 GitHub 更新仓库。");
        string page=version==null?"latest":$"tag/v{version}";
        return new Uri($"https://github.com/{repo}/releases/{page}");
    }

    public static Uri DirectDownloadUri(ReleaseUpdate update)=>update.Asset;

    public static Version Current
    {
        get
        {
            var version=typeof(ReleaseUpdate).Assembly.GetName().Version!;
            return new(version.Major,version.Minor,version.Build);
        }
    }

    public static ReleaseUpdate? Parse(string repo,Version local,byte[] json)
    {
        using var doc=JsonDocument.Parse(json);
        var root=doc.RootElement;
        if(root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())return null;
        var tag=root.GetProperty("tag_name").GetString()??"";
        if(!Regex.IsMatch(tag,@"\Av?[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") ||
            !Version.TryParse(tag.TrimStart('v'),out var version) || version.ToString()!=tag.TrimStart('v'))
            throw new InvalidDataException("正式版标签应类似 v0.75.1。");
        if(version<=local)return null;
        var items=root.GetProperty("assets").EnumerateArray().Where(a=>a.GetProperty("name").GetString()==AssetName).ToArray();
        if(items.Length!=1)throw new InvalidDataException($"发现 v{version}，尚未发布 {AssetName}。");
        var file=items[0];
        long size=file.GetProperty("size").GetInt64();
        var url=$"https://github.com/{repo}/releases/download/{tag}/{AssetName}";
        string digest=file.TryGetProperty("digest",out var hash)?hash.GetString()??"":"";
        if(file.GetProperty("state").GetString()!="uploaded" || size is <=0 or >MaxSize ||
            !string.Equals(file.GetProperty("browser_download_url").GetString(),url,StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(digest,@"\Asha256:[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("发布包地址、大小或 GitHub SHA-256 摘要无效，未下载。");
        string notes=root.TryGetProperty("body",out var body)?body.GetString()?.Trim()??"":"";
        return new(repo,version,notes.Length>2500?notes[..2500]+"…":notes,digest[7..].ToUpperInvariant(),size,new Uri(url));
    }
}

public static class ReleaseMirrors
{
    public static Uri? NormalizePrefix(string input)
    {
        if(string.IsNullOrWhiteSpace(input))return null;
        string value=input.Trim();
        if(!Uri.TryCreate(value,UriKind.Absolute,out var uri) || !uri.IsWellFormedOriginalString() ||
           uri.Scheme!="https" || !uri.IsDefaultPort || uri.UserInfo!="" || uri.Query!="" || uri.Fragment!="")
            throw new InvalidDataException("更新服务器地址无效。");
        return new Uri(uri.AbsoluteUri.TrimEnd('/'));
    }

    public static IReadOnlyList<Uri> BuiltIn { get; }=LoadMirrors();

    private static IReadOnlyList<Uri> LoadMirrors()
    {
        var mirrors=new List<Uri>();
        string? custom=typeof(ReleaseMirrors).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a=>a.Key=="DefaultUpdateMirror")?.Value;
        try
        {
            if(NormalizePrefix(custom??"") is {} prefix)mirrors.Add(prefix);
        }
        catch(InvalidDataException) { /* Ignore a malformed optional build setting. */ }
        mirrors.Add(new Uri("https://gh-proxy.com/"));
        mirrors.Add(new Uri("https://hk.gh-proxy.org/"));
        mirrors.Add(new Uri("https://ghproxy.net/"));
        return mirrors.AsReadOnly();
    }

    public static IReadOnlyList<Uri> ForAsset(Uri asset,IReadOnlyList<Uri> mirrors)
    {
        var urls=new List<Uri>{asset};
        foreach(var mirror in mirrors)
        {
            if(NormalizePrefix(mirror.OriginalString) is not {} prefix)continue;
            var url=new Uri($"{prefix.AbsoluteUri.TrimEnd('/')}/{asset.AbsoluteUri}");
            if(!urls.Contains(url))urls.Add(url);
        }
        return urls;
    }
}

public sealed class ReleaseClient(HttpClient http,IReadOnlyList<Uri>? mirrors)
{
    public ReleaseClient(HttpClient http) : this(http,null) { }

    private async Task<HttpResponseMessage> Fetch(Uri url,bool asset,CancellationToken token,
        string? allowedMirrorHost=null,bool probe=false)
    {
        for(int n=0;n<4;n++)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.UserAgent.ParseAdd("Zaomeng-Windows/"+ReleaseUpdate.Current);
            if(!asset)request.Headers.Accept.ParseAdd("application/vnd.github+json");
            if(probe)request.Headers.Range=new RangeHeaderValue(0,63);
            var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
            if(response.StatusCode==HttpStatusCode.OK || probe && response.StatusCode==HttpStatusCode.PartialContent)
            {
                if((probe || allowedMirrorHost!=null) &&
                   string.Equals(response.Content.Headers.ContentType?.MediaType,"text/html",StringComparison.OrdinalIgnoreCase))
                {
                    response.Dispose();
                    throw new InvalidDataException("更新服务器未返回有效的更新包。");
                }
                return response;
            }
            using(response)
            {
                if(asset && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308 &&
                   response.Headers.Location is {IsAbsoluteUri:true,Scheme:"https",IsDefaultPort:true,UserInfo:""} redirect &&
                   (redirect.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com" ||
                    allowedMirrorHost!=null && (redirect.Host==allowedMirrorHost || redirect.Host=="github.com")))
                {url=redirect;continue;}
                string source=allowedMirrorHost==null?"GitHub":"更新服务器";
                throw new InvalidDataException(response.StatusCode switch {
                    HttpStatusCode.NotFound=>"找不到公开仓库、正式版或对应的更新包。",
                    HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests=>$"{source} 暂时限制请求，请稍后再试。",
                    _=>$"{source} 未返回有效内容（HTTP {(int)response.StatusCode}）。"
                });
            }
        }
        throw new InvalidDataException("更新地址重定向次数过多。");
    }

    private static async Task Copy(HttpContent content,Stream dest,long limit,CancellationToken token,TimeSpan? idleTimeout=null)
    {
        if(content.Headers.ContentLength>limit)throw new InvalidDataException("更新内容过大。");
        // ResponseHeadersRead ends HttpClient's timeout before the body is streamed.
        using var idle=idleTimeout.HasValue?CancellationTokenSource.CreateLinkedTokenSource(token):null;
        idle?.CancelAfter(idleTimeout.GetValueOrDefault());
        token=idle?.Token??token;
        using var input=await content.ReadAsStreamAsync(token);
        var buffer=new byte[65536];
        long count=0;
        int size;
        while((size=await input.ReadAsync(buffer,token))>0)
        {
            if((count+=size)>limit)throw new InvalidDataException("下载大小超出声明值。");
            await dest.WriteAsync(buffer.AsMemory(0,size),token);
            idle?.CancelAfter(idleTimeout.GetValueOrDefault());
        }
    }

    public async Task<ReleaseUpdate?> Check(string repository,CancellationToken token)
    {
        string repo=UpdatePreferences.Normalize(repository);
        if(repo=="")throw new InvalidDataException("请先设置 GitHub 更新仓库。");
        using var reply=await Fetch(new Uri($"https://api.github.com/repos/{repo}/releases/latest"),false,token);
        using var data=new MemoryStream();
        await Copy(reply.Content,data,1024*1024,token);
        return ReleaseUpdate.Parse(repo,ReleaseUpdate.Current,data.ToArray());
    }

    private sealed record Candidate(Uri Url,string? MirrorHost);

    private static bool IsSourceFailure(Exception error)=>
        error is HttpRequestException or HttpIOException or InvalidDataException or OperationCanceledException;

    private async Task<Candidate?> Probe(Candidate candidate,CancellationToken token)
    {
        try
        {
            using var reply=await Fetch(candidate.Url,true,token,candidate.MirrorHost,probe:true);
            using var stream = await reply.Content.ReadAsStreamAsync(token);
            var header = new byte[64];
            await stream.ReadExactlyAsync(header, token);
            return header[0] == 0x50 && header[1] == 0x4B ? candidate : null;
        }
        catch(Exception ex) when(IsSourceFailure(ex) || ex is IOException) {return null;}
    }

    private async Task PrioritizeFastest(List<Candidate> candidates,CancellationToken token)
    {
        using var race=CancellationTokenSource.CreateLinkedTokenSource(token);
        race.CancelAfter(TimeSpan.FromSeconds(4));
        var pending=candidates.Select(candidate=>Probe(candidate,race.Token)).ToList();
        try
        {
            while(pending.Count>0)
            {
                var finished=await Task.WhenAny(pending).WaitAsync(race.Token);
                pending.Remove(finished);
                if(await finished is not {} winner)continue;
                candidates.Remove(winner);
                candidates.Insert(0,winner);
                break;
            }
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested) { /* Keep the original order. */ }
        finally
        {
            race.Cancel();
            await Task.WhenAll(pending);
        }
    }

    public async Task Download(ReleaseUpdate update,string zip,CancellationToken token)
    {
        if(mirrors is not {Count:>0})
        {
            await DownloadFrom(new(update.Asset,null),update,zip,token);
            return;
        }

        token.ThrowIfCancellationRequested();
        var candidates=ReleaseMirrors.ForAsset(update.Asset,mirrors)
            .Select(url=>new Candidate(url,url==update.Asset?null:url.Host)).ToList();
        // Reserve time for fallback even if a slow stream never goes idle.
        var started = System.Diagnostics.Stopwatch.StartNew();
        await PrioritizeFastest(candidates,token);
        foreach(var candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            File.Delete(zip);
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                if (candidate != candidates[^1])
                {
                    var remaining = TimeSpan.FromMinutes(3) - started.Elapsed;
                    var budget = Math.Min(45_000, remaining.TotalMilliseconds / 2);
                    if (http.Timeout > TimeSpan.Zero)
                        budget = Math.Min(budget, http.Timeout.TotalMilliseconds);
                    attempt.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, budget)));
                }
                await DownloadFrom(candidate,update,zip,attempt.Token);
                token.ThrowIfCancellationRequested();
                return;
            }
            catch(Exception ex) when(IsSourceFailure(ex))
            {
                File.Delete(zip);
                token.ThrowIfCancellationRequested();
                if(candidate==candidates[^1])throw;
            }
        }
    }

    private async Task DownloadFrom(Candidate candidate,ReleaseUpdate update,string zip,CancellationToken token)
    {
        using var reply=await Fetch(candidate.Url,true,token,candidate.MirrorHost);
        await using var file=new FileStream(zip,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true);
        await Copy(reply.Content,file,update.Size,token,mirrors is {Count:>0}?http.Timeout:null);
        file.Position=0;
        if(file.Length!=update.Size || Convert.ToHexString(await SHA256.HashDataAsync(file,token))!=update.Sha256)
            throw new InvalidDataException("下载内容与 GitHub 的 SHA-256 摘要不符，已停止更新。");
    }
}
