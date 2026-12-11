<#
AutoTest R1 source-wide consistency gate.
Run locally before Release builds; does not touch USB, firmware, engineering
resources, inspection records, or the git working tree.
Checks real source files on disk, not a curated list of XAML screenshots.
#>
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$hostRoot = Split-Path -Parent $PSScriptRoot
$sourceRoot = Join-Path $hostRoot 'src'
$failures = New-Object 'System.Collections.Generic.List[string]'
$excludeDirs = '[\\/](?:bin|obj)[\\/]'
function Read-Source([string]$relative) {
    $path = Join-Path $hostRoot ($relative.Replace('/', [IO.Path]::DirectorySeparatorChar))
    if (-not (Test-Path -LiteralPath $path)) {
        $failures.Add("Missing required source: $relative")
        return ''
    }
    return [IO.File]::ReadAllText($path, [Text.Encoding]::UTF8)
}
function Need([bool]$condition, [string]$message) {
    if (-not $condition) { $failures.Add($message) }
}
if (-not (Test-Path -LiteralPath $sourceRoot)) {
    throw "Missing R1 sources at $sourceRoot"
}
$cs = @(Get-ChildItem $sourceRoot -Filter '*.cs' -File -Recurse |
    Where-Object { $_.FullName -notmatch $excludeDirs })
$xaml = @(Get-ChildItem $sourceRoot -Filter '*.xaml' -File -Recurse |
    Where-Object { $_.FullName -notmatch $excludeDirs })
$tests = @(Get-ChildItem (Join-Path $hostRoot 'tests') -Filter '*.cs' -File -Recurse |
    Where-Object { $_.FullName -notmatch $excludeDirs })
Need ($tests.Count -ge 120) "Incomplete C# regression tests: $($tests.Count) files"
Need ($cs.Count -ge 300) "Incomplete C# source tree: $($cs.Count) files"
Need ($xaml.Count -ge 45) "Incomplete WPF XAML source tree: $($xaml.Count) files"

# Shared project, TEST navigation and state ownership.
$main = Read-Source 'src/AutoTest.Desktop/Shell/MainWindowViewModel.cs'
Need ($main.Contains('_workspace.Current?.Definition.Name')) '工程名称必须来自唯一 ProjectDefinition.Name'
Need ($main.Contains('projects.Length == 1 ? "TEST 顺序"')) '工程树须以 TEST 顺序呈现唯一测试项目'
$testUi = Read-Source 'src/AutoTest.Desktop/Testing/TestProjectWorkbenchView.xaml'
Need ($testUi.Contains('Text="TEST 顺序"')) 'TEST 编辑区不允许重现第二个工程名称'
$operatorUi = Read-Source 'src/AutoTest.Desktop/Shell/AutomaticTestHomeView.xaml'
Need ($operatorUi.Contains('ProductionStepTimeline')) '生产检测必须滚动呈现真实执行步骤'
Need ($operatorUi.Contains('ShowProductionFlashProgress')) '生产检测须展示真实烧录进度'
Need (-not $operatorUi.Contains('ECU烧录')) '生产显示标题禁止恢复 ECU烧录'

# Scan routing, frozen preparation and authorized TEST START use one rule.
$matcher = Read-Source 'src/AutoTest.Application/Production/EcuProjectBarcodeMatch.cs'
$station = Read-Source 'src/AutoTest.Application/Production/StationEcuProjectRegistry.cs'
$prepare = Read-Source 'src/AutoTest.Application/Production/ProductionPreparationService.cs'
$session = Read-Source 'src/AutoTest.Application/TestExecution/RealTestWorkbenchService.Project.cs'
Need ($matcher.Contains('void RequireMatch(')) '扫码工程匹配规则缺少启动前验证入口'
Need ($station.Contains('EcuProjectBarcodeMatch.Matches(')) '工位扫码未使用统一匹配器'
Need ($prepare.Contains('EcuProjectBarcodeMatch.ValidRaw(') -or $prepare.Contains('fullBarcode.Length > 256')) '冻结准备缺少扫码长度校验'
Need ($session.Contains('EcuProjectBarcodeMatch.RequireMatch(')) '真实执行入口未核实同一匹配规则'

# Runtime RECORD and source WAVE evidence are different, single-owned roots.
$runner = Read-Source 'src/AutoTest.Application/TestExecution/RealTestWorkbenchService.cs'
$archive = Read-Source 'src/AutoTest.Application/Production/ProductionInspectionCapture.cs'
$certification = Read-Source 'src/AutoTest.Records/Operator/ProductionInspectionArchive.cs'
$wave = Read-Source 'src/AutoTest.Application/TestExecution/RecordedRealRunEvidenceFinalizer.cs'
$operator = Read-Source 'src/AutoTest.Desktop/Shell/AutomaticTestHomeViewModel.Run.cs'
$history = Read-Source 'src/AutoTest.Desktop/Shell/RecordHistoryWindow.xaml.cs'
Need ($runner.Contains('projectSession?.RecordRoot')) '测试证据未沿用同一工位记录目录'
Need ($runner.Contains('artifacts, recordRoot)')) '运行归档仍依赖工程数据路径而非固定的 RECORD 根目录'
Need ($session.Contains('Path.Combine(RecordRoot,')) '整组记录未写入固定输出根目录'
Need ($archive.Contains('"project-run/summary.json"') -and
    $archive.Contains('"project-run/can-timeline.json"')) '生产归档未纳入整组 TEST 会话及连续 CAN 时间线'
Need ($archive.Contains('Path.Combine(_recordRoot, "test-records"')) '完整归档仍从工程资源目录读取用例记录'
Need ($certification.Contains('ProjectRunId') -and
    $certification.Contains('cases/')) '正式记录提交未核对整组会话与每个 TEST 用例的真实证据'
Need ($archive.Contains('var waveFolder = Path.GetFullPath(waveEvidenceDirectory)') -and
    $archive.Contains('InspectionOutputStorage.WaveEvidenceDirectory(_recordRoot)')) '生产归档未核实 TEST 波形证据来自当前固定数据目录'
Need ($operator.Contains('InspectionOutputStorage.WaveEvidenceDirectory(receiptDataRoot)')) '生产调度未绑定当前运行的数据存储波形证据目录'
Need ($wave.Contains('InspectionOutputStorage.WaveEvidenceDirectory(_root)')) '证据校验器未读取当前运行的真实波形来源'
Need ($operator.Contains('outputDirectory: receiptDataRoot')) '生产调度未传递冻结的记录目录'
Need ($history.Contains('InspectionOutputStorage.ReadKnownRoots()')) '历史记录未查询所有已选择的存储根目录'
Need ($operator.Contains('Path.Combine(receiptDataRoot, "test-records")')) '未在硬件动作前核查内部记录目录'

# Analyze every file and report the exact source path rather than guessing.
foreach ($file in $cs) {
    $src = [IO.File]::ReadAllText($file.FullName)
    if ([regex]::IsMatch($src, '\b(?:StationBarcodeMatcher|EcuProductionBarcode)\b')) {
        $failures.Add("Duplicate retired barcode rule in $($file.FullName)")
    }
}
# Removed business APIs must disappear from tests as well as production code.
# A retired class name in a filename is harmless; executable references are not.
foreach ($file in $tests) {
    $testText = [IO.File]::ReadAllText($file.FullName)
    if ([regex]::IsMatch($testText, '\bEcuProductionBarcode\b|\bStationBarcodeMatcher\s*\.')) {
        $failures.Add("Regression test still references a removed API: $($file.FullName)")
    }
}
# Human-facing workspaces may not display internal fallback / revision codes.
foreach ($relative in @(
    'src/AutoTest.Desktop/Shell/MainWindowViewModel.cs',
    'src/AutoTest.Desktop/Testing/TestProjectWorkbenchViewModel.cs',
    'src/AutoTest.Desktop/Testing/TestStepInspector.xaml.cs',
    'src/AutoTest.Desktop/Configuration/ConfigurationWorkbenchViewModel.cs'
)) {
    $uiSource = Read-Source $relative
    if ([regex]::IsMatch($uiSource, '"(?:BLOCKED_BY_|BLOCKED_PREFLIGHT|STALE_REFERENCE:)')) {
        $failures.Add("Internal diagnostic code leaked into user-facing text: $relative")
    }
}
foreach ($file in $xaml) {
    $src = [IO.File]::ReadAllText($file.FullName)
    try {
        $xml = New-Object System.Xml.XmlDocument
        $xml.XmlResolver = $null
        $xml.LoadXml($src)
    }
    catch {
        $failures.Add("Invalid XAML XML: $($file.FullName): $($_.Exception.Message)")
        continue
    }
    foreach ($match in [regex]::Matches($src, 'ColumnHeaderHeight\s*=\s*"([0-9]+)"')) {
        if ([int]$match.Groups[1].Value -lt 34) {
            $failures.Add("Table header below 34 DIP: $($file.FullName): $($match.Value)")
        }
    }
    # Only UI attributes: comments and backend messages are not operator copy.
    if ([regex]::IsMatch($src,
        '(?:Text|Content|Header)="[^"]*(?:BLOCKED_RESOURCE|旧格式|新格式|SHA256)[^"]*"')) {
        $failures.Add("Internal developer text visible in $($file.FullName)")
    }
}
$tables = Read-Source 'src/AutoTest.Desktop/Themes/Controls/Tables.xaml'
Need ($tables.Contains('Property="FontFamily" Value="{StaticResource UiFont}"')) '共享表头未指定中文字形'
Need ($tables.Contains('Property="MinHeight" Value="34"')) '共享表头缺少防裁切高度'
$monitor = Read-Source 'src/AutoTest.Desktop/Hardware/EngineeringCanMonitorView.xaml'
Need ($monitor.Contains('HeaderRowHeight="36"')) 'Syncfusion CAN 监视表头高度应大于中文字体行高'
Need ($monitor.Contains('TargetType="{x:Type syncfusion:GridHeaderCellControl}"') -and
    $monitor.Contains('HeaderStyle="{StaticResource CanMonitorHeaderCell}"')) 'Syncfusion CAN 监视须单独使用中文表头字体'
Write-Host ("Product consistency checked {0} source C#, {1} test C#, {2} XAML." -f $cs.Count, $tests.Count, $xaml.Count)
if ($failures.Count -gt 0) {
    foreach ($problem in $failures) { Write-Error $problem -ErrorAction Continue }
    exit 1
}
Write-Host 'PASS: cross-workspace source consistency.'
exit 0
