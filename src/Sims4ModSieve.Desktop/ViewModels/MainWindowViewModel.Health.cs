using System.Diagnostics;
using System.IO;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Desktop.Infrastructure;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private HealthResultSession healthSession = new();
    private CancellationTokenSource? healthCancellation;

    public AsyncRelayCommand StartHealthScanCommand { get; private set; } = null!;
    public RelayCommand CancelHealthScanCommand { get; private set; } = null!;
    public RelayCommand CopyHealthPathCommand { get; private set; } = null!;
    public RelayCommand OpenHealthFolderCommand { get; private set; } = null!;
    public bool IsConflictHealth => IsConflictVisible && conflictSection == "health";
    public bool IsConflictWorkPage => IsConflictBasic || IsConflictHealth;
    public bool IsHealthScanning => healthSession.State == HealthRunState.Scanning;
    public bool IsHealthComplete => healthSession.State == HealthRunState.Complete;
    public HealthCheckReport? HealthReport => healthSession.Report;
    public IReadOnlyList<object> HealthRows => healthSession.Rows;
    public bool ShowHealthPlaceholder => HealthRows.Count == 0;
    public string HealthPlaceholderText => IsHealthComplete && HealthReport?.HasNoProblems == true
        ? "没有发现问题" : healthSession.Status;
    public string HealthStatus => healthSession.Status;
    public AsyncRelayCommand StartConflictWorkScanCommand => IsConflictHealth ? StartHealthScanCommand : StartConflictScanCommand;
    public RelayCommand CancelConflictWorkScanCommand => IsConflictHealth ? CancelHealthScanCommand : CancelConflictScanCommand;
    public bool IsConflictWorkScanning => IsConflictHealth ? IsHealthScanning : IsConflictScanning;
    public bool IsConflictWorkNotScanning => !IsConflictWorkScanning;
    public string ConflictWorkStatus => IsConflictHealth ? HealthStatus : ConflictStatus;
    public string ConflictWorkProgressText => IsConflictHealth ? "" : ConflictProgressText;
    public string ConflictWorkPhase => IsConflictHealth ? "" : ConflictPhase;
    public bool ConflictWorkIndeterminate => IsConflictHealth || ConflictIndeterminate;

    private void InitializeHealth()
    {
        StartHealthScanCommand = new AsyncRelayCommand(StartHealthScanAsync,
            _ => FailHealthSession(healthSession), () => !IsBusy && ConflictSources.Any(source => source.IsEnabled));
        CancelHealthScanCommand = new RelayCommand(_ => healthCancellation?.Cancel(), _ => IsHealthScanning && healthCancellation is not null);
        CopyHealthPathCommand = new RelayCommand(value =>
        {
            if (value is not HealthIssue issue) return;
            try { conflictDetailsCopy(issue.Path); }
            catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException or UnauthorizedAccessException)
            { fileActionDialogs.ShowProblems("复制未完成", [new(issue.Path, "无法复制完整路径，请重试")]); }
        }, CanUseHealthPath);
        OpenHealthFolderCommand = new RelayCommand(value =>
        {
            if (value is not HealthIssue issue) return;
            try
            {
                var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                start.ArgumentList.Add("/select,");
                start.ArgumentList.Add(issue.Path);
                Process.Start(start);
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException)
            { fileActionDialogs.ShowProblems("无法打开文件夹", [new(issue.Path, exception.Message)]); }
        }, CanUseHealthPath);
    }

    private bool CanUseHealthPath(object? value) => !IsBusy && value is HealthIssue { Path.Length: > 0 };

    private void ResetHealthSession()
    {
        healthCancellation?.Cancel();
        healthSession = new();
        RefreshHealthResults();
    }

    private void PublishHealthReport(HealthResultSession session, HealthCheckReport report)
    {
        if (!ReferenceEquals(session, healthSession)) return;
        session.Report = report;
        session.State = HealthRunState.Complete;
        session.Status = report.HasNoProblems ? "没有发现问题"
            : report.IsComplete ? "检查完成" : "检查完成，部分项目未完成检查";
        session.Rows = report.Issues.GroupBy(issue => issue.Group).SelectMany(group =>
            new object[] { new HealthGroupHeader(group.Key switch
            {
                HealthIssueGroup.ReadStatus => "读取状态",
                HealthIssueGroup.Structure => "文件结构",
                _ => "未完成项",
            }) }.Concat(group)).ToArray();
        RefreshHealthResults();
    }

    private void FailHealthSession(HealthResultSession session)
    {
        if (!ReferenceEquals(session, healthSession)) return;
        session.State = HealthRunState.Failed;
        session.Status = "健康检查没有完成，请重试";
        RefreshHealthResults();
    }

    private async Task StartHealthScanAsync()
    {
        RefreshAvailability();
        var sources = ConflictSources.Where(source => source.IsEnabled)
            .Select((source, index) => new ScanSource(source.Path, source.Path, true, index, source.Name)).ToArray();
        var modsRoot = ModsRoot;
        var options = new ConflictScanOptions(DuplicateHashConcurrency, new WindowsStorageProfile());
        ResetHealthSession();
        var session = healthSession;
        using var cancellation = new CancellationTokenSource();
        healthCancellation = cancellation;
        session.State = HealthRunState.Scanning;
        session.Status = "正在检查文件结构与读取状态…";
        IsBusy = true;
        RefreshHealthResults();
        try
        {
            var report = await Task.Run(async () =>
            {
                var packages = await packageConflictScanner.ScanAsync(new(sources)
                    { Options = options, CollectHealthData = true }, cancellationToken: cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                var scripts = await scriptModuleScanner.ScanAsync(new(sources), cancellationToken: cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                return new HealthCheckService().Analyze(packages, scripts, modsRoot, cancellation.Token);
            }, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            PublishHealthReport(session, report);
        }
        catch (OperationCanceledException)
        {
            if (!ReferenceEquals(session, healthSession)) return;
            session.State = HealthRunState.Cancelled;
            session.Status = "检查已取消，本次检查未完成";
            RefreshHealthResults();
        }
        catch (Exception)
        {
            FailHealthSession(session);
        }
        finally
        {
            if (ReferenceEquals(healthCancellation, cancellation))
            {
                healthCancellation = null;
                IsBusy = false;
                RefreshHealthResults();
            }
        }
    }

    private void RefreshHealthResults()
    {
        foreach (var name in new[] { nameof(IsConflictHealth), nameof(IsConflictWorkPage), nameof(IsHealthScanning),
            nameof(IsHealthComplete), nameof(HealthReport), nameof(HealthRows), nameof(ShowHealthPlaceholder),
            nameof(HealthPlaceholderText), nameof(HealthStatus), nameof(StartConflictWorkScanCommand),
            nameof(CancelConflictWorkScanCommand), nameof(IsConflictWorkScanning), nameof(IsConflictWorkNotScanning),
            nameof(ConflictWorkStatus), nameof(ConflictWorkProgressText), nameof(ConflictWorkPhase), nameof(ConflictWorkIndeterminate) })
            OnPropertyChanged(name);
        StartHealthScanCommand?.RaiseCanExecuteChanged();
        CancelHealthScanCommand?.RaiseCanExecuteChanged();
        CopyHealthPathCommand?.RaiseCanExecuteChanged();
        OpenHealthFolderCommand?.RaiseCanExecuteChanged();
    }
}
