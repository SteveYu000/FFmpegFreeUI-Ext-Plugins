using System.IO;
using System.Diagnostics;
using System.Text.Json;
using VideoEnhancer;

internal static partial class Program
{
    private static (int Code,string Output,string Error) Capture(BackendRequest request,CancellationToken token=default)
    {
        using var job=BackendServiceJob.Start(request,token);
        var output=job.Output.ReadToEndAsync();
        var errors=job.Error.ReadToEndAsync();
        if(!job.Wait(10000)){job.Cancel();throw new TimeoutException("管理服务测试超时");}
        return (job.ResultCode,output.GetAwaiter().GetResult(),errors.GetAwaiter().GetResult());
    }

    private static void TestManagementServices()
    {
        System.Console.WriteLine("运行：DLL 管理服务、并发隔离与取消");
        string runtime=Path.Combine(_root,"services"),user=Path.Combine(runtime,"models","User");
        string model=Path.Combine(user,"SR","Fixture","sample","model.pth");
        Directory.CreateDirectory(Path.GetDirectoryName(model)!);
        File.WriteAllBytes(model,[1]);
        File.WriteAllText(Path.Combine(user,"model-catalog.json"),JsonSerializer.Serialize(new{
            schemaVersion=1,models=new[]{new{id="direct",displayName="类型化测试模型",relativePath="User/SR/Fixture/sample/model.pth",
                task="upscale",architecture="Fixture",purpose="SR",format="pth",scale=2,sha256="",size=1,importedAtUtc="",backends=new[]{"cuda"}}}}));
        BackendServices.ConfigureRuntime(runtime);
        var list=Task.Run(()=>Capture(new(BackendAction.ListUserModels)));
        var invalid=Task.Run(()=>Capture(new(BackendAction.DeleteUserModel){ModelId="missing"}));
        Task.WaitAll(list,invalid);
        using var catalog=JsonDocument.Parse(list.Result.Output);
        Check(list.Result.Code==0&&catalog.RootElement[0].GetProperty("id").GetString()=="direct"&&list.Result.Error=="","并发模型清单读取不混入其他操作的错误");
        Check(invalid.Result.Code!=0&&invalid.Result.Error.Contains("未找到指定")&&invalid.Result.Output=="","并发失败操作返回独立诊断");

        var update=Capture(new(BackendAction.UpdateUserModel){ModelId="direct",Capabilities=new("Fixture","SR",4,8,["cuda"])});
        using var updated=JsonDocument.Parse(update.Output);
        Check(update.Code==0&&updated.RootElement[0].GetProperty("scale").GetInt32()==4&&updated.RootElement[0].GetProperty("inputMultiple").GetInt32()==8,
            "类型化模型能力修改写入目录清单");
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        var cancelled=Capture(new(BackendAction.DeleteUserModel){ModelId="direct"},cancel.Token);
        Check(cancelled.Code!=0&&File.Exists(model),"已取消请求不执行模型删除");

        TestManagementChildCancellation(runtime,model);
        var removed=Capture(new(BackendAction.DeleteUserModel){ModelId="direct"});
        using var empty=JsonDocument.Parse(Capture(new(BackendAction.ListUserModels)).Output);
        Check(removed.Code==0&&!File.Exists(model)&&empty.RootElement.GetArrayLength()==0,"类型化删除同步清理模型与清单");

        // 归档清理覆盖后端更新下载包与插件 ZIP 更新包，并跳过未完成下载。
        string backendDownloads=Path.Combine(runtime,".videoenhancer-backend-update","downloads");
        string updatePackages=Path.Combine(runtime,".update","packages","1.0.0");
        Directory.CreateDirectory(backendDownloads);Directory.CreateDirectory(updatePackages);
        string doneBackend=Path.Combine(backendDownloads,"done.7z");
        string partialBackend=Path.Combine(backendDownloads,"partial.7z");
        string doneZip=Path.Combine(updatePackages,"VideoEnhancer-1.0.0-win-x64.zip");
        File.WriteAllBytes(doneBackend,[1,2,3]);
        File.WriteAllBytes(partialBackend,[4,5,6]);File.WriteAllBytes(partialBackend+".part",[7]);
        File.WriteAllBytes(doneZip,[8,9,10]);
        var cleaned=Capture(new(BackendAction.CleanDownloadArchives));
        Check(cleaned.Code==0&&!File.Exists(doneBackend)&&!File.Exists(doneZip)&&File.Exists(partialBackend),
            "清理归档删除已完成后端包与插件更新包，保留未完成下载");

        // 卸载 RTX 运行组件同步清理对应的 .installed 标记。
        string rtxRel="Bin/rtx-video/RTXVideoRuntime_20261004.7z";
        string rtxRoot=Path.Combine(runtime,"bin","rtx-video");
        string markerDir=Path.Combine(runtime,"bin",".downloads");
        Directory.CreateDirectory(rtxRoot);Directory.CreateDirectory(markerDir);
        File.WriteAllText(Path.Combine(rtxRoot,".installed-version"),rtxRel);
        string markerKey=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(rtxRel.ToUpperInvariant())));
        string markerFile=Path.Combine(markerDir,markerKey+".installed");
        File.WriteAllText(markerFile,"abc");
        var rtxDeleted=Capture(new(BackendAction.DeleteDownloadModel){Path=rtxRel});
        Check(rtxDeleted.Code==0&&!Directory.Exists(rtxRoot)&&!File.Exists(markerFile),"卸载 RTX 运行组件同时清理目录与安装标记");

        BackendServices.ConfigureRuntime(Path.Combine(_root,"runtime"));
    }

    private static void TestManagementChildCancellation(string runtime,string model)
    {
        string python=Path.Combine(runtime,"python","python"),backend=Path.Combine(runtime,"python","backend");
        Directory.CreateDirectory(python);Directory.CreateDirectory(backend);
        foreach(string file in Directory.EnumerateFiles(AppContext.BaseDirectory))
            File.Copy(file,Path.Combine(python,Path.GetFileName(file)),true);
        File.Copy(Path.Combine(AppContext.BaseDirectory,"VideoEnhancer.Tests.exe"),Path.Combine(python,"python.exe"),true);
        string marker=Path.Combine(runtime,"child.pid");
        Environment.SetEnvironmentVariable("VIDEOENHANCER_TEST_SERVICE_CHILD",marker);
        try
        {
            using var token=new CancellationTokenSource();
            using var job=BackendServiceJob.Start(new(BackendAction.InspectUpscaleModel){Path=model},token.Token);
            var output=job.Output.ReadToEndAsync();var errors=job.Error.ReadToEndAsync();
            Until(()=>File.Exists(marker),TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            int pid=int.Parse(File.ReadAllText(marker));token.Cancel();
            Check(job.Wait(10000)&&job.ResultCode!=0,"取消令牌终止等待中的 DLL 模型检测任务");
            bool exited;try{using var child=Process.GetProcessById(pid);exited=child.HasExited;}catch(ArgumentException){exited=true;}
            Check(exited&&File.Exists(model),"取消管理操作关闭其真实子进程并保留模型");
            Task.WaitAll(output,errors);

            // 直接启动隔离解释器，验证没有使用锁的进程也会阻止后端更新。
            File.Delete(marker);
            var start = new ProcessStartInfo(Path.Combine(python, "python.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            start.ArgumentList.Add("inspect_upscale_models.py");
            start.ArgumentList.Add(model);
            using var active = Process.Start(start)!;
            try
            {
                Until(() => File.Exists(marker), TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
                string channel = Path.Combine(runtime, "test-channel.json");
                File.WriteAllText(channel, """{"schemaVersion":1,"latestVersion":"two","full":{"path":"full.7z","size":10,"sha256":""},"patches":[]}""");
                var request = new BackendRequest(BackendAction.UpdateBackend) { ChannelSource = channel };
                var busy = Capture(request);
                Check(busy.Code != 0 && busy.Error.Contains("BACKEND_BUSY|") &&
                    busy.Error.Contains($"PID {active.Id}") && !busy.Error.Contains("BACKEND_BUSY_PROCESS|"),
                    "活动父进程启动的便携 Python 可识别占用，不能自动结束");
                var forced = Capture(request with {
                    ConfirmedBackendProcess = new(active.Id, active.StartTime.ToFileTimeUtc())
                });
                Check(forced.Code != 0 && forced.Error.Contains("选定进程仍在被调用") && !active.HasExited,
                    "后端重新核验结束请求，保留仍在使用的进程");
            }
            finally
            {
                if (!active.HasExited) active.Kill();
                active.WaitForExit(5000);
            }
        }
        finally{Environment.SetEnvironmentVariable("VIDEOENHANCER_TEST_SERVICE_CHILD",null);}
    }
}
