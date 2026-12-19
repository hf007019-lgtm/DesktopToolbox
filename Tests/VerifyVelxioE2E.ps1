$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

[System.Reflection.Assembly]::LoadFrom("E:\Projects\DesktopToolbox\dist\DesktopToolbox.exe") | Out-Null

Write-Host "=== 1. 加载用户工具箱默认数据目录 (%LOCALAPPDATA%\DesktopToolbox) ==="
$store = New-Object DesktopToolbox.Services.DataStoreService
$settings = $store.LoadSettings()
$cats = $store.LoadCategories()
$tools = $store.LoadTools()

Write-Host ("DataDirectory: " + $store.DataDirectory)
Write-Host ("Categories count: " + $cats.Count)
Write-Host ("Existing tools count: " + $tools.Count)

$hasEmb = $false
foreach ($c in $cats) { if ($c.Id -eq "cat_embedded") { $hasEmb = $true; break } }
if (-not $hasEmb) { throw "Missing built-in cat_embedded category in user categories.json!" }

Write-Host "=== 2. 在线分析 GitHub 仓库 davidmonterocrespo24/velxio ==="
$api = New-Object DesktopToolbox.Services.GitHubApiService
$analyzer = New-Object DesktopToolbox.Services.ProjectAnalyzerService($api)
$repo = $api.FetchRepoMetadata("davidmonterocrespo24", "velxio", $settings.GitHubToken, [System.Threading.CancellationToken]::None)
$analysis = $analyzer.Analyze($repo, $cats, $settings)
Write-Host ("InstallMethod=" + $analysis.InstallMethod + " Category=" + $analysis.SuggestedCategoryId + " Adapter=" + $analysis.RecommendedAdapterId + " CanAutoDeploy=" + $analysis.CanAutoDeploy)

if ($analysis.InstallMethod -ne [DesktopToolbox.Models.InstallMethod]::VelxioSimulator) {
    throw "ProjectAnalyzerService did not classify Velxio as VelxioSimulator!"
}

Write-Host "=== 3. 执行 DeploymentEngine 真实部署至 E:\APP\DesktopToolboxTools\velxio ==="
if ($settings.PythonEnvironments -eq $null -or $settings.PythonEnvironments.Count -eq 0) {
    $settings.PythonEnvironments = [DesktopToolbox.Services.PythonEnvService]::DiscoverLocalEnvironments()
}
if (Test-Path "E:\APP\DesktopToolboxTools\velxio\src") {
    # 若上次中断未完整克隆，先检查 backend\app\main.py，不完整则清理
    if (-not (Test-Path "E:\APP\DesktopToolboxTools\velxio\src\backend\app\main.py")) {
        Remove-Item "E:\APP\DesktopToolboxTools\velxio\src" -Recurse -Force -ErrorAction SilentlyContinue
    }
}
$engine = New-Object DesktopToolbox.Services.DeploymentEngine
# 注意：PowerShell ScriptBlock 委托不能在 .NET Process 异步输出线程直接执行 Write-Host（无 Runspace），因此此处传 $null
$deployRes = $engine.Deploy($analysis, "cat_embedded", "嵌入式与电路仿真", $settings, [System.Threading.CancellationToken]::None, $null)
if (-not $deployRes.IsSuccess) {
    throw ("Velxio deploy failed at " + $deployRes.FailedStep + ": " + $deployRes.ErrorMessage + " / " + $deployRes.Suggestion)
}
Write-Host ("Deploy success: " + $deployRes.Tool.DeploymentSummary)

Write-Host "=== 4. 保存/更新 Velxio 到 tools.json（严格保留现有工具） ==="
$existingIdx = -1
for ($i = 0; $i -lt $tools.Count; $i++) {
    if ($tools[$i].AdapterId -eq "velxio" -or $tools[$i].GitHubRepo -eq "davidmonterocrespo24/velxio") {
        $existingIdx = $i; break
    }
}
if ($existingIdx -ge 0) {
    $deployRes.Tool.Id = $tools[$existingIdx].Id
    $deployRes.Tool.CreatedAt = $tools[$existingIdx].CreatedAt
    $deployRes.Tool.LaunchCount = $tools[$existingIdx].LaunchCount
    $deployRes.Tool.IsFavorite = $tools[$existingIdx].IsFavorite
    $tools[$existingIdx] = $deployRes.Tool
} else {
    $tools.Add($deployRes.Tool)
}
$store.SaveTools($tools)
Write-Host ("Tools saved cleanly. Total tools now: " + $tools.Count)

Write-Host "=== 5. 启动 Velxio 服务并验证 HTTP / API / 本地 .vlx 项目闭环 / 端口冲突 / 停止 ==="
$mgr = New-Object DesktopToolbox.Services.VelxioManagerService($deployRes.Tool.InstallDirectory)
$url = $null; $msg = $null
$started = $mgr.StartService(3080, $settings, $false, [ref]$url, [ref]$msg)
Write-Host ("StartService result=" + $started + " msg=" + $msg)
if (-not $started) {
    Write-Host "--- Server Log Tail ---"
    Write-Host ($mgr.ReadServerLogsTail(80))
    throw "Velxio StartService failed!"
}

try {
    $hResp = Invoke-WebRequest -Uri ($url + "/health") -UseBasicParsing -TimeoutSec 10
    Write-Host ("GET /health -> HTTP " + $hResp.StatusCode + " " + $hResp.Content)
    if ($hResp.StatusCode -ne 200) { throw "Health endpoint did not return 200" }

    $idxResp = Invoke-WebRequest -Uri ($url + "/") -UseBasicParsing -TimeoutSec 10
    Write-Host ("GET / -> HTTP " + $idxResp.StatusCode + " len=" + $idxResp.Content.Length)
    if ($idxResp.StatusCode -ne 200 -or ($idxResp.Content -notmatch "<div id=""root""")) {
        throw "Root SPA html missing!"
    }

    $edResp = Invoke-WebRequest -Uri ($url + "/editor") -UseBasicParsing -TimeoutSec 10
    if ($edResp.StatusCode -ne 200 -or ($edResp.Content -notmatch "<div id=""root""")) {
        throw "/editor SPA fallback failed!"
    }

    $aiDef = Invoke-RestMethod -Uri ($url + "/api/local-ext/ai/defaults") -TimeoutSec 10
    Write-Host ("GET /api/local-ext/ai/defaults -> model=" + $aiDef.model)

    $stResp = Invoke-RestMethod -Uri ($url + "/api/local-ext/status") -TimeoutSec 10
    Write-Host ("GET /api/local-ext/status -> runtimeMode=" + $stResp.runtimeMode + ", stm32=" + $stResp.capabilities.stm32Simulation + ", rpi=" + $stResp.capabilities.rpiLinuxSimulation + ", esp32c6Reg=" + $stResp.capabilities.esp32c6Registered)

    $saveBody = @{
        name = "e2e_verify_proj"
        payload = @{
            format = "velxio-project"
            version = 1
            boards = @(@{ id = "b1"; boardKind = "uno"; x = 0; y = 0; activeFileGroupId = "g1" })
            fileGroups = @{ g1 = @(@{ name = "sketch.ino"; content = "void setup(){}" }) }
            components = @()
            wires = @()
            activeBoardId = "b1"
        }
    } | ConvertTo-Json -Depth 6
    $postRes = Invoke-RestMethod -Uri ($url + "/api/local-ext/projects") -Method Post -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($saveBody))
    Write-Host ("POST /api/local-ext/projects -> ok=" + $postRes.ok + " file=" + $postRes.fileName)

    $diskFile = Join-Path $mgr.ProjectsDirectory "e2e_verify_proj.vlx"
    if (-not (Test-Path $diskFile)) { throw ("Vlx project was not saved on E: disk: " + $diskFile) }

    $listRes = Invoke-RestMethod -Uri ($url + "/api/local-ext/projects")
    $foundSaved = $false
    foreach ($p in $listRes.projects) { if ($p.fileName -eq "e2e_verify_proj.vlx") { $foundSaved = $true } }
    if (-not $foundSaved) { throw "Saved .vlx missing in GET /api/local-ext/projects!" }

    Invoke-RestMethod -Uri ($url + "/api/local-ext/projects/e2e_verify_proj.vlx") -Method Delete | Out-Null
    if (Test-Path $diskFile) { throw "Delete .vlx did not remove file!" }

    $occ = $null
    $busy = [DesktopToolbox.Services.VelxioManagerService]::CheckPortConflict(3080, [ref]$occ)
    Write-Host ("CheckPortConflict(3080) while running -> " + $busy + " (" + $occ + ")")
    if (-not $busy) { throw "CheckPortConflict failed to detect active 3080 listener!" }
}
finally {
    $stopMsg = $null
    $mgr.StopService($settings, [ref]$stopMsg) | Out-Null
    Write-Host ("StopService -> " + $stopMsg)
    Start-Sleep -Milliseconds 600
    $occAfter = $null
    $stillBusy = [DesktopToolbox.Services.VelxioManagerService]::CheckPortConflict(3080, [ref]$occAfter)
    Write-Host ("Port 3080 in use after stop -> " + $stillBusy)
}

Write-Host "ALL_VELXIO_E2E_PASSED"
