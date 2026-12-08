using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Tests;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class UpdateInstallerHandoffTests
{
    [TestMethod]
    public async Task StartInstallerAcceptsCompleteHandoffAndRemovesHandoffWithoutTemporaryFiles()
    {
        using var files = new TempDirectory();
        var application = files.CreateDirectory("Application 安装目录");
        var download = CreateDownload(files.Path);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string? handoff = null;
        Task? installer = null;
        Process StartFakeInstaller(ProcessStartInfo start)
        {
            Assert.AreEqual(download.Path, start.FileName);
            Assert.AreEqual(files.Path, start.WorkingDirectory);
            Assert.IsTrue(start.UseShellExecute);
            CollectionAssert.AreEquivalent(new[] { "/SILENT", "/SP-", "/NORESTART", "/SIEVEWAITPID=" + Environment.ProcessId,
                "/DIR=" + application }, start.ArgumentList.Where(argument => !argument.StartsWith("/SIEVEHANDOFF=", StringComparison.Ordinal)).ToArray());
            handoff = start.ArgumentList.Single(argument => argument.StartsWith("/SIEVEHANDOFF=", StringComparison.Ordinal))["/SIEVEHANDOFF=".Length..];
            installer = Task.Run(async () =>
            {
                var temporary = handoff + ".tmp";
                await File.WriteAllTextAsync(temporary, download.Version, new UTF8Encoding(false), timeout.Token);
                File.Move(temporary, handoff);
                var acceptance = handoff + ".accepted";
                while (!File.Exists(acceptance)) await Task.Delay(10, timeout.Token);
                // 与安装器一样在文件出现后立即读取，保留确认文件供返回后的断言检查。
                CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(download.Version), await File.ReadAllBytesAsync(acceptance, timeout.Token));
            }, timeout.Token);
            return Process.GetCurrentProcess();
        }

        try
        {
            await UpdateCheckService.StartInstallerAsync(download, application, application, StartFakeInstaller, timeout.Token);
            Assert.IsNotNull(installer);
            await installer;
            Assert.IsNotNull(handoff);
            Assert.AreEqual(download.Version, await File.ReadAllTextAsync(handoff + ".accepted", timeout.Token));
            Assert.IsFalse(File.Exists(handoff));
            Assert.IsFalse(Directory.EnumerateFiles(files.Path, "*.tmp").Any());
        }
        finally
        {
            await timeout.CancelAsync();
            if (installer is not null)
            {
                try { await installer; }
                catch (OperationCanceledException) { }
            }
        }
    }

    [TestMethod]
    public async Task StartInstallerRejectsWrongHandoffVersionWithoutAcceptance()
    {
        using var files = new TempDirectory();
        var application = files.CreateDirectory("Application 安装目录");
        var download = CreateDownload(files.Path);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string? handoff = null;
        Task? installer = null;
        Process StartFakeInstaller(ProcessStartInfo start)
        {
            handoff = start.ArgumentList.Single(argument => argument.StartsWith("/SIEVEHANDOFF=", StringComparison.Ordinal))["/SIEVEHANDOFF=".Length..];
            installer = Task.Run(async () =>
            {
                var temporary = handoff + ".tmp";
                await File.WriteAllTextAsync(temporary, "wrong-version", new UTF8Encoding(false), timeout.Token);
                File.Move(temporary, handoff);
            }, timeout.Token);
            return Process.GetCurrentProcess();
        }

        try
        {
            var exception = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                UpdateCheckService.StartInstallerAsync(download, application, application, StartFakeInstaller, timeout.Token));
            Assert.AreEqual("更新交接信息无效", exception.Message);
            Assert.IsNotNull(installer);
            await installer;
            Assert.IsNotNull(handoff);
            Assert.AreEqual("wrong-version", await File.ReadAllTextAsync(handoff, timeout.Token));
            Assert.IsFalse(File.Exists(handoff + ".accepted"));
            Assert.IsFalse(Directory.EnumerateFiles(files.Path, "*.tmp").Any());
        }
        finally
        {
            await timeout.CancelAsync();
            if (installer is not null)
            {
                try { await installer; }
                catch (OperationCanceledException) { }
            }
        }
    }

    private static DownloadedUpdate CreateDownload(string directory)
    {
        // 复用程序集的真实版本资源，不跳过生产代码的版本和 SHA-256 校验；该文件不会执行。
        var path = Path.Combine(directory, "setup.exe");
        File.Copy(typeof(UpdateCheckService).Assembly.Location, path);
        var version = FileVersionInfo.GetVersionInfo(path).ProductVersion!.Trim();
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        return new(version, path, hash);
    }
}
