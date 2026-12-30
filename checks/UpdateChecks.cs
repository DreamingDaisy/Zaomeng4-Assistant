using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DreamAssistant.Core;

internal static class UpdateChecks
{
    private sealed class Fake(Func<Uri,HttpResponseMessage> reply):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
            =>Task.FromResult(reply(request.RequestUri!));
    }
    private sealed class AsyncFake(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> reply):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
            =>reply(request,token);
    }
    private sealed class Trickle(byte[] bytes) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            await Task.Delay(30, token);
            return await base.ReadAsync(buffer[..1], token);
        }
    }

    public static void Run(string root,Action<string,Action> check,Action<bool,string> assert,Action<Action> reject)
    {
        check("release_version_matches_candidate", () =>
            assert(ReleaseUpdate.Current == new Version(0, 77, 3), "release version"));
        var folder=Path.Combine(root,"updater-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        const string repo="demo/test";
        byte[] payload = [0x50, 0x4B, 3, 4, ..new byte[96]];
        string hash=Convert.ToHexString(SHA256.HashData(payload));
        string tag=$"v{ReleaseUpdate.Current.Major+1}.2.10";
        byte[] Release(string? value=null,bool preview=false,string? digest=null,string host="github.com",string asset=ReleaseUpdate.AssetName)
            =>JsonSerializer.SerializeToUtf8Bytes(new{tag_name=value??tag,draft=false,prerelease=preview,body="新版本",assets=new[]{
                new{name=asset,state="uploaded",size=payload.Length,digest="sha256:"+(digest??hash),
                browser_download_url=$"https://{host}/{repo}/releases/download/{value??tag}/{asset}"}}});
        check("update_source_validation_override_and_disable",()=>{
            assert(UpdatePreferences.Normalize(" https://github.com/demo/test.git ")==repo,"repo");
            foreach(string invalid in new[]{"..","owner/..","https://other.example/demo/test","demo/test?key=1","demo/test/extra","demo/a\\b"})
                reject(()=>UpdatePreferences.Normalize(invalid));
            File.WriteAllText(Path.Combine(folder,"update-repository.txt"),repo);
            assert(UpdatePreferences.Load(folder,folder)==new UpdatePreferences(UpdatePreferences.BuiltIn==""?repo:UpdatePreferences.BuiltIn),"bundled");
            new UpdatePreferences("",false).Save(folder);
            assert(UpdatePreferences.Load(folder,folder)==new UpdatePreferences("",false),"override");
        });
        check("release_page_and_direct_download_links",()=>{
            assert(ReleaseUpdate.ReleasePageUri(" https://github.com/demo/test.git/ ").AbsoluteUri==
                "https://github.com/demo/test/releases/latest","latest");
            var update=ReleaseUpdate.Parse(repo,ReleaseUpdate.Current,Release())!;
            assert(ReleaseUpdate.ReleasePageUri(repo,update.Version).AbsoluteUri==
                $"https://github.com/demo/test/releases/tag/{tag}","tag");
            assert(ReleaseUpdate.DirectDownloadUri(update).AbsoluteUri==
                $"https://github.com/demo/test/releases/download/{tag}/Zaomeng-Windows.zip","asset");
        });
        check("release_page_rejects_empty_or_untrusted_source",()=>{
            foreach(string source in new[]{"","  ","http://github.com/demo/test","https://github.com.example/demo/test",
                "https://github.com@other.example/demo/test","demo/..","demo/test?x","demo/test#tag","demo/test/extra"})
                reject(()=>ReleaseUpdate.ReleasePageUri(source));
        });
        check("release_tags_numeric_and_stable",()=>{
            var local=new Version(0,75,9);
            assert(ReleaseUpdate.Parse(repo,local,Release("v0.75.10"))?.Version==new Version(0,75,10),"numeric");
            foreach(var input in new[]{Release("v0.75.9"),Release("0.74.100"),Release(preview:true)})
                assert(ReleaseUpdate.Parse(repo,local,input)==null,"ignore");
            foreach(var input in new[]{Release("v0.77.2-rc"),Release(digest:""),Release(host:"other.example"),Release(asset:"source.zip")})
                reject(()=>ReleaseUpdate.Parse(repo,local,input));
        });
        check("release_mock_github_download_hash_redirect_and_truncation",()=>{
            foreach(var mode in new[]{"ok","size","hash","redirect"})
            {
                using var http=new HttpClient(new Fake(url=>{
                    if(url.Host=="api.github.com")
                    {
                        assert(url.AbsolutePath=="/repos/demo/test/releases/latest","latest");
                        return new(HttpStatusCode.OK){Content=new ByteArrayContent(Release())};
                    }
                    if(url.Host=="github.com")return new(HttpStatusCode.Found){
                        Headers={Location=new Uri(mode=="redirect"?"https://bad.example/download":"https://release-assets.githubusercontent.com/download")}};
                    assert(url.Host=="release-assets.githubusercontent.com","unexpected network destination");
                    return new(HttpStatusCode.OK){Content=new ByteArrayContent(mode=="hash"?new byte[payload.Length]:mode=="size"?[1,2]:payload)};
                }));
                var client=new ReleaseClient(http);
                var release=client.Check(repo,CancellationToken.None).GetAwaiter().GetResult()!;
                var zip=Path.Combine(folder,mode+".zip");
                void Download()=>client.Download(release,zip,CancellationToken.None).GetAwaiter().GetResult();
                if(mode=="ok"){Download();assert(File.ReadAllBytes(zip).SequenceEqual(payload),"zip");}
                else reject(Download);
            }
        });
        var mirror=new Uri("https://update.example.com/");
        var updateAsset=ReleaseUpdate.Parse(repo,ReleaseUpdate.Current,Release())!;
        check("release_mirror_prefix_validation",()=>{
            assert(ReleaseMirrors.NormalizePrefix("  ")==null,"optional prefix");
            assert(ReleaseMirrors.NormalizePrefix(" https://update.example.com/ ")==mirror,"https");
            var prefix=ReleaseMirrors.NormalizePrefix("https://update.example.com:443/files///")!;
            assert(prefix.AbsoluteUri=="https://update.example.com/files","trim path");
            foreach(string invalid in new[]{"http://update.example.com","https://user@update.example.com",
                "https://update.example.com?a=1","https://update.example.com/#tag","https://update.example.com:444/",
                "update.example.com","https://","/relative"})
                reject(()=>ReleaseMirrors.NormalizePrefix(invalid));
            var urls=ReleaseMirrors.ForAsset(updateAsset.Asset,[prefix,prefix,mirror]);
            assert(urls.Count==3 && urls[0]==updateAsset.Asset &&
                urls[1].AbsoluteUri==$"{prefix.AbsoluteUri}/{updateAsset.Asset.AbsoluteUri}" &&
                urls[2].AbsoluteUri==mirror.AbsoluteUri+updateAsset.Asset.AbsoluteUri,"order and deduplication");
            assert(ReleaseMirrors.BuiltIn.TakeLast(3).Select(m=>m.Host).SequenceEqual(
                ["gh-proxy.com","hk.gh-proxy.org","ghproxy.net"]),"built-in order");
        });

        HttpResponseMessage Bytes(byte[] data)=>new(HttpStatusCode.OK){Content=new ByteArrayContent(data)};
        HttpResponseMessage Redirect(string url)=>new(HttpStatusCode.Found){Headers={Location=new Uri(url)}};
        check("release_mirror_never_supplies_metadata_or_digest",()=>{
            foreach(var mode in new[]{"redirect","bad-digest"})
            {
                int calls=0;
                using var http=new HttpClient(new Fake(url=>{
                    calls++;
                    assert(url.AbsoluteUri=="https://api.github.com/repos/demo/test/releases/latest","GitHub API only");
                    return mode=="redirect"?Redirect(mirror.AbsoluteUri):Bytes(Release(digest:new string('g',64)));
                }));
                reject(()=>new ReleaseClient(http,[mirror]).Check(repo,CancellationToken.None).GetAwaiter().GetResult());
                assert(calls==1,"metadata must not retry on mirrors");
            }
        });
        check("release_mirror_empty_list_preserves_direct_create_new",()=>{
            int calls=0;
            using var http=new HttpClient(new AsyncFake((request,_)=>{
                calls++;
                assert(request.RequestUri==updateAsset.Asset && request.Headers.Range==null,"direct only");
                return Task.FromResult(Bytes(payload));
            }));
            var path=Path.Combine(folder,"existing.zip");
            File.WriteAllText(path,"keep");
            reject(()=>new ReleaseClient(http,[]).Download(updateAsset,path,CancellationToken.None).GetAwaiter().GetResult());
            assert(calls==1 && File.ReadAllText(path)=="keep","direct CreateNew");
        });
        void Race(string mode)
        {
            var full=new List<string>();
            var zip=Path.Combine(folder,mode+".part");
            File.WriteAllText(zip,"stale");
            CancellationToken directProbe=default;
            using var http=new HttpClient(new AsyncFake(async (request,token)=>{
                var url=request.RequestUri!;
                if(url.Host=="api.github.com")
                {
                    assert(request.Headers.Range==null && url.AbsolutePath=="/repos/demo/test/releases/latest","metadata");
                    return Bytes(Release());
                }
                bool direct=url==updateAsset.Asset;
                assert(direct || url.AbsoluteUri==mirror.AbsoluteUri+updateAsset.Asset.AbsoluteUri,"unexpected destination");
                if(request.Headers.Range is {} range)
                {
                    assert(range.ToString()=="bytes=0-63","probe range");
                    if(direct)
                    {
                        directProbe=token;
                        await Task.Delay(250,token);
                        return Bytes(payload);
                    }
                    return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(payload[..64]) };
                }
                assert(!File.Exists(zip),"stale or unverified file left behind");
                full.Add(url.Host);
                if(direct)return Bytes(payload);
                return mode switch {
                    "tampered"=>Bytes(new byte[payload.Length]),
                    "truncated"=>Bytes([1,2]),
                    "oversized"=>Bytes([..payload,0]),
                    "server"=>new(HttpStatusCode.InternalServerError),
                    "html"=>new(HttpStatusCode.OK){Content=new StringContent("<html/>",null,"text/html")},
                    "redirect"=>Redirect("https://evil.example/payload"),
                    "timeout"=>throw new TaskCanceledException(),
                    "network"=>throw new HttpRequestException(),
                    "interrupted"=>throw new HttpIOException(HttpRequestError.ResponseEnded),
                    _=>Bytes(payload)
                };
            }));
            var client=new ReleaseClient(http,[mirror]);
            var release=client.Check(repo,CancellationToken.None).GetAwaiter().GetResult()!;
            client.Download(release,zip,CancellationToken.None).GetAwaiter().GetResult();
            assert(directProbe.IsCancellationRequested,"losing probe cancelled");
            assert(full.SequenceEqual(mode=="fast"?[mirror.Host]:new[]{mirror.Host,"github.com"}),mode+" full order");
            assert(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip)))==hash,mode+" verified bytes");
        }
        check("U01_trickling_winner_yields_to_verified_direct_download", () =>
        {
            var full = new List<string>();
            using var http = new HttpClient(new AsyncFake(async (request, token) =>
            {
                bool direct = request.RequestUri == updateAsset.Asset;
                if (request.Headers.Range != null)
                {
                    if (direct) await Task.Delay(100, token);
                    return Bytes(payload[..64]);
                }
                full.Add(request.RequestUri!.Host);
                return direct ? Bytes(payload) : new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StreamContent(new Trickle(payload)) };
            })) { Timeout = TimeSpan.FromMilliseconds(300) };
            var zip = Path.Combine(folder, "trickle.part");
            new ReleaseClient(http, [mirror]).Download(updateAsset, zip, CancellationToken.None).GetAwaiter().GetResult();
            assert(full.SequenceEqual([mirror.Host, "github.com"]) && File.ReadAllBytes(zip).SequenceEqual(payload),
                "continuous progress must not consume the fallback budget");
        });
        check("U01_short_or_non_zip_probe_cannot_win", () =>
        {
            foreach (var invalid in new[] { payload[..63], new byte[64] })
            {
                using var http = new HttpClient(new AsyncFake(async (request, token) =>
                {
                    if (request.RequestUri != updateAsset.Asset)
                    {
                        assert(request.Headers.Range != null, "invalid mirror won");
                        return Bytes(invalid);
                    }
                    if (request.Headers.Range != null) await Task.Delay(30, token);
                    return Bytes(payload);
                }));
                new ReleaseClient(http, [mirror]).Download(updateAsset, Path.Combine(folder, "bad-probe.part"),
                    CancellationToken.None).GetAwaiter().GetResult();
            }
        });
        check("release_mirror_racing_picks_fastest_source",()=>Race("fast"));
        check("release_mirror_tampered_hash_falls_back_to_github",()=>Race("tampered"));
        check("release_mirror_rejects_untrusted_redirect_and_falls_back",()=>Race("redirect"));
        check("release_mirror_size_network_and_timeout_fallback",()=>{
            foreach(string mode in new[]{"truncated","oversized","server","html","timeout","network","interrupted"})Race(mode);
        });
        check("release_mirror_failed_probes_preserve_order_and_safe_redirects",()=>{
            var full=new List<string>();
            var second=new Uri("https://second.example/");
            using var http=new HttpClient(new AsyncFake((request,_)=>{
                var url=request.RequestUri!;
                if(request.Headers.Range!=null)
                    return Task.FromResult<HttpResponseMessage>(url.Host==mirror.Host
                        ?new(HttpStatusCode.OK){Content=new StringContent("<html/>",null,"text/html")}
                        :new(HttpStatusCode.ServiceUnavailable));
                full.Add(url.Host);
                return Task.FromResult(url.Host switch {
                    "github.com" when url==updateAsset.Asset=>Redirect("https://github.com/login"),
                    "update.example.com"=>Redirect("https://update.example.com:444/bad"),
                    "second.example" when url.AbsolutePath!="/next"=>Redirect("https://second.example/next"),
                    "second.example"=>Redirect("https://github.com/download"),
                    "github.com" when url.AbsolutePath=="/download"=>Redirect("https://objects.githubusercontent.com/release"),
                    "objects.githubusercontent.com"=>Bytes(payload),
                    _=>throw new InvalidOperationException("unsafe redirect")
                });
            }));
            var zip=Path.Combine(folder,"all-probes-failed.part");
            new ReleaseClient(http,[mirror,second]).Download(updateAsset,zip,CancellationToken.None).GetAwaiter().GetResult();
            assert(full.SequenceEqual(["github.com",mirror.Host,second.Host,second.Host,"github.com","objects.githubusercontent.com"])
                && File.ReadAllBytes(zip).SequenceEqual(payload),"probe failures must not discard candidates");
        });
        check("release_mirror_final_failure_and_cancellation_clean_up",()=>{
            foreach(bool cancel in new[]{false,true})
            {
                using var outer=new CancellationTokenSource();
                int attempts=0;
                using var http=new HttpClient(new AsyncFake((request,_)=>{
                    if(request.Headers.Range!=null)return Task.FromResult(Bytes(payload));
                    attempts++;
                    if(cancel)outer.Cancel();
                    return Task.FromResult(attempts==1?Bytes([..payload,0]):Bytes(new byte[payload.Length]));
                }));
                var zip=Path.Combine(folder,"failed.part");
                try
                {
                    new ReleaseClient(http,[mirror]).Download(updateAsset,zip,outer.Token).GetAwaiter().GetResult();
                    throw new InvalidOperationException("unexpected download success");
                }
                catch(OperationCanceledException) when(cancel) {}
                catch(InvalidDataException ex) when(!cancel) {assert(ex.Message.Contains("SHA-256"),"last error");}
                assert(attempts==(cancel?1:2) && !File.Exists(zip),"cleanup and stop on outer cancellation");
            }
        });
        check("update_rejects_user_data_traversal_links_and_wrong_hash",()=>{
            foreach(string invalid in new[]{"UserData/workspace.json","backend/../UserData/tmp","backend/bad:stream","runtimes/a\\b","backend/CON","backend/x.","backend/link"})
            {
                var path=Path.Combine(folder,Guid.NewGuid()+".zip");
                using(var z=ZipFile.Open(path,ZipArchiveMode.Create))
                {
                    var e=z.CreateEntry(UpdatePackage.Folder+invalid);
                    if(invalid.EndsWith("link"))e.ExternalAttributes=unchecked((int)0xa0000000);
                }
                var version=Version.Parse(tag[1..]);
                reject(()=>UpdatePackage.Extract(path,hash,version,folder+"-bad"));
                try{UpdatePackage.Extract(path,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),version,folder+"-bad");throw new Exception("accepted invalid entry");}
                catch(InvalidDataException ex){assert(!ex.Message.Contains("缺少启动程序"),"rejected before required-file check");}
            }
        });
        check("update_keeps_custom_or_unpaired_tables_and_ignores_user_data",()=>{
            var dir=Path.Combine(folder,"reports");
            var reports=Directory.CreateDirectory(Path.Combine(dir,"对照表")).FullName;
            string[] files=["日常75字段对照","功能369项对照","功能370项对照","主线65关核对",
                "310件打造属性对照","317件打造属性对照","我的备注"];
            foreach(var name in files)File.WriteAllText(Path.Combine(reports,name+".csv"),"personal");
            var profile=Directory.CreateDirectory(Path.Combine(dir,"UserData","对照表")).FullName;
            File.WriteAllText(Path.Combine(profile,"功能369项对照.csv"),"private");
            assert(UpdatePackage.CleanSupersededReports(dir)==0 &&
                Directory.GetFiles(reports).Length==files.Length &&
                Directory.GetFiles(profile).Length==1,"no deletion by filename alone");
        });
        check("update_mid_install_error_restores_files_and_preserves_overrides",()=>{
            var dest=Directory.CreateDirectory(Path.Combine(folder,"mid")).FullName;
            var stage=Directory.CreateDirectory(Path.Combine(folder,"midstage")).FullName;
            void Before(string file,string text)=>File.WriteAllText(Path.Combine(dest,file),text);
            Before("update-repository.txt","local/test"); Before(UpdatePackage.Exe,"old");
            File.WriteAllText(Path.Combine(stage,"update-repository.txt"),"unused/source");
            File.WriteAllText(Path.Combine(stage,"DreamAssistant.Core.dll"),"add");
            bool restarted=false;
            reject(()=>UpdatePackage.ReplaceFiles(dest,stage,Path.Combine(folder,"midbak"),
                ["update-repository.txt","DreamAssistant.Core.dll",UpdatePackage.Exe],()=>restarted=true));
            assert(!restarted && File.ReadAllText(Path.Combine(dest,UpdatePackage.Exe))=="old" &&
                File.ReadAllText(Path.Combine(dest,"update-repository.txt"))=="local/test" &&
                !File.Exists(Path.Combine(dest,"DreamAssistant.Core.dll")),"rolled back before restart");
        });
        check("update_preserves_profiles_and_rolls_back_failed_restart",()=>{
            foreach(bool fail in new[]{false,true})
            {
                string dest=Path.Combine(folder,"app"+fail),stage=Path.Combine(folder,"new"+fail);
                Directory.CreateDirectory(Path.Combine(dest,"UserData"));
                Directory.CreateDirectory(stage);
                File.WriteAllText(Path.Combine(dest,"UserData","workspace.json"),"profile");
                File.WriteAllText(Path.Combine(dest,UpdatePackage.Exe),"old");
                File.WriteAllText(Path.Combine(stage,UpdatePackage.Exe),"new");
                File.WriteAllText(Path.Combine(stage,"DreamAssistant.Core.dll"),"add");
                void Apply()=>UpdatePackage.ReplaceFiles(dest,stage,Path.Combine(folder,"old"+fail),["DreamAssistant.Core.dll",UpdatePackage.Exe],
                    ()=>{if(fail)throw new IOException("restart failed");});
                if(fail)reject(Apply);else Apply();
                assert(File.ReadAllText(Path.Combine(dest,"UserData","workspace.json"))=="profile" &&
                    File.ReadAllText(Path.Combine(dest,UpdatePackage.Exe))==(fail?"old":"new") &&
                    File.Exists(Path.Combine(dest,"DreamAssistant.Core.dll"))!=fail,"rollback");
            }
        });
    }
}
