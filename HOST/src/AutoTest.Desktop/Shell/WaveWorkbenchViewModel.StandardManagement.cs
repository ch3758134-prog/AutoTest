using System.IO;
using AutoTest.Desktop.Configuration;
using AutoTest.Desktop.Projects;
using AutoTest.Specialists.Wave;

namespace AutoTest.Desktop.Shell;

public sealed partial class WaveWorkbenchViewModel
{
    public bool CanManageStandard =>
        !_closed && !IsIndependentArchive && _project.Current is not null &&
        !IsCapturing && !IsObserving && !_acquisitionRunning &&
        !_realTest.IsRunning && !_savingReference;

    private void AssertCanManage()
    {
        if (!CanManageStandard)
            throw new InvalidOperationException(
                "请先停止采集和测试，并打开当前 ECU 工程，再管理标准。");
    }

    public async Task RenameStandardAsync(WaveStandardGroup standard, string name)
    {
        AssertCanManage();
        _savingReference = true;
        RefreshCaptureCommands();
        try
        {
            await WaveStandardManagementService.RenameAsync(
                _project, standard, name);
            Status = "已重命名标准波形：“" + name + "”。原始数据未改变。";
            Refresh();
        }
        finally
        {
            _savingReference = false;
            RefreshCaptureCommands();
        }
    }

    public async Task RemoveStandardAsync(WaveStandardGroup standard)
    {
        AssertCanManage();
        _savingReference = true;
        RefreshCaptureCommands();
        try
        {
            await WaveStandardManagementService.RemoveAsync(_project, standard);
            Status = "已从标准列表移除“" + standard.Name +
                "”。历史采集和比较证据仍然保留。";
            Refresh();
        }
        finally
        {
            _savingReference = false;
            RefreshCaptureCommands();
        }
    }

    /// <summary>
    /// Re-publish an existing, SHA-verified physical capture as the new
    /// standard. A session with an A/B sidecar uses that exact explicit cut;
    /// otherwise only the standard workbench's reliable automatic crop is
    /// accepted. No arbitrary replay or invented waveform is permitted.
    /// </summary>
    public async Task ReplaceStandardAsync(WaveStandardGroup standard,
        WaveSessionItem session)
    {
        AssertCanManage();
        var sourceRoot = WaveSourceRoot ??
            throw new InvalidOperationException("当前没有工程波形数据。");
        var sourceIdentity = WaveSourceIdentity;
        _savingReference = true;
        RefreshCaptureCommands();
        try
        {
            var captured = await Task.Run(() =>
            {
                var evidence = new WaveEvidenceStore(Path.Combine(sourceRoot, "evidence"));
                var waves = session.EvidenceIds.Select(id =>
                {
                    var document = evidence.Read(new AutoTest.Core.EvidenceRef(id));
                    if (document.Kind != "Capture")
                        throw new InvalidDataException("替换来源必须是完整的真实采集记录。");
                    return document.Actual;
                }).ToArray();
                if (waves.Length == 0)
                    throw new InvalidDataException("所选采集记录没有有效波形。");
                var crop = WaveCropStore.Read(sourceRoot, session.Id, session.EvidenceIds);
                var suggestion = crop is { HasSelection: true }
                    ? null : WaveCropAnalysis.Suggest(waves, []);
                var start = crop is { HasSelection: true }
                    ? crop.StartSeconds!.Value
                    : suggestion is { Reliable: true }
                        ? suggestion.StartSeconds!.Value
                        : throw new InvalidDataException(
                            "这条采集记录尚无可靠的 A/B 截取范围。请先在历史记录中确认截取。");
                var end = crop is { HasSelection: true }
                    ? crop.EndSeconds!.Value
                    : suggestion!.EndSeconds!.Value;
                return WaveCropAnalysis.ForStandard(waves, start, end);
            });
            if (_closed || WaveSourceIdentity != sourceIdentity)
                throw new InvalidOperationException("波形来源已经切换，已取消替换。");
            await WaveStandardManagementService.ReplaceAsync(
                _project, standard, captured);
            Status = "已用真实采集记录替换标准“" + standard.Name +
                "”；旧标准和原始采集仍保留在历史证据中。";
            Refresh();
        }
        finally
        {
            _savingReference = false;
            RefreshCaptureCommands();
        }
    }
}
