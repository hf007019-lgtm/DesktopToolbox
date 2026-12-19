$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
[System.Reflection.Assembly]::LoadFrom("E:\Projects\DesktopToolbox\dist\DesktopToolbox.exe") | Out-Null

$ecoRoot = Join-Path "E:\Projects\DesktopToolbox\obj" ("EcoE2E_" + [Guid]::NewGuid().ToString("N").Substring(0, 6))
$dataDir = Join-Path $ecoRoot "_data"
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null

$store = New-Object DesktopToolbox.Services.DataStoreService($dataDir)
$cats = $store.LoadCategories()
$settings = New-Object DesktopToolbox.Models.AppSettings
$settings.ManagedToolsRootDirectory = $ecoRoot
$settings.PythonEnvironments = [DesktopToolbox.Services.PythonEnvService]::DiscoverLocalEnvironments()

$api = New-Object DesktopToolbox.Services.GitHubApiService
$analyzer = New-Object DesktopToolbox.Services.ProjectAnalyzerService($api)
$engine = New-Object DesktopToolbox.Services.DeploymentEngine
$launcher = New-Object DesktopToolbox.Services.ToolLauncherService
$cts = New-Object System.Threading.CancellationTokenSource

try {
    # ============================================================
    # 测试三：普通桌面便携软件 (Orama-Interactive/Pixelorama)
    # ============================================================
    Write-Host "=== Test 3: Portable Desktop App (Orama-Interactive/Pixelorama) ==="
    $pixRepo = $api.FetchRepoMetadata("Orama-Interactive", "Pixelorama", "", $cts.Token)
    $pixAna = $analyzer.Analyze($pixRepo, $cats, $settings)
    if ($pixAna.SuggestedCategoryId -ne "cat_image") {
        throw "Pixelorama 应分类为 cat_image，实际为: $($pixAna.SuggestedCategoryId)"
    }
    $pixRes = $engine.Deploy($pixAna, $pixAna.SuggestedCategoryId, $pixAna.SuggestedCategoryName, $settings, $cts.Token, $null)
    if (-not $pixRes.IsSuccess -or -not (Test-Path $pixRes.Tool.TargetPath)) {
        throw "Pixelorama 部署失败: $($pixRes.ErrorMessage)"
    }
    Write-Host ("[PASS] Pixelorama 下载解压并识别 EXE 成功: " + $pixRes.Tool.TargetPath + " | 分类=" + $pixRes.Tool.CategoryName)

    $err = $null
    $pixPlan = $launcher.BuildPlan($pixRes.Tool, $settings, [ref]$err)
    $pixLaunch = $launcher.Launch($pixRes.Tool, $pixPlan, $null)
    if (-not $pixLaunch.IsSuccess) { throw "Pixelorama 启动失败: $($pixLaunch.UserMessage)" }
    Start-Sleep -Seconds 3
    $pixAlive = Get-Process | Where-Object { $_.ProcessName -like "Pixelorama*" -and $_.Path -eq $pixRes.Tool.TargetPath }
    Write-Host ("[PASS] Pixelorama 一键启动成功 (运行进程数=" + ($pixAlive | Measure-Object).Count + ")")
    foreach ($pp in $pixAlive) { Stop-Process -Id $pp.Id -Force -ErrorAction SilentlyContinue }

    # ============================================================
    # 测试四：Python 开源项目 (tldr-pages/tldr-python-client)
    # ============================================================
    Write-Host "=== Test 4: Python Source Project (tldr-pages/tldr-python-client) ==="
    $pyRepo = $api.FetchRepoMetadata("tldr-pages", "tldr-python-client", "", $cts.Token)
    $pyAna = $analyzer.Analyze($pyRepo, $cats, $settings)
    $pyRes = $engine.Deploy($pyAna, $pyAna.SuggestedCategoryId, $pyAna.SuggestedCategoryName, $settings, $cts.Token, $null)
    if (-not $pyRes.IsSuccess) { throw "Python 项目部署失败: $($pyRes.ErrorMessage)" }
    $venvPy = Join-Path $pyRes.Tool.InstallDirectory ".venv\Scripts\python.exe"
    if (-not (Test-Path $venvPy)) { throw "未创建独立 .venv: $venvPy" }
    Write-Host ("[PASS] Python 独立 .venv 与依赖安装成功: " + $pyRes.Tool.TargetPath + " | Python=" + $pyRes.Tool.PythonEnvId)

    # 持久化重载后验证 CLI --version 执行
    $tlist = New-Object 'System.Collections.Generic.List[DesktopToolbox.Models.ToolItem]'
    $tlist.Add($pixRes.Tool)
    $tlist.Add($pyRes.Tool)
    $store.SaveTools($tlist)
    $storeReload = New-Object DesktopToolbox.Services.DataStoreService($dataDir)
    $reloadedTools = $storeReload.LoadTools()
    $pyReloaded = $reloadedTools[1]
    $exitOut = 0
    $tldrOut = [DesktopToolbox.Services.ToolAdapterRegistry]::CaptureCommandOutput($venvPy, "`"$($pyReloaded.TargetPath)`" --version", $pyReloaded.WorkingDirectory, 8000, [ref]$exitOut)
    if ($exitOut -ne 0) { throw "Python 工具重启重载后运行 --version 失败 (Exit=$exitOut): $tldrOut" }
    Write-Host ("[PASS] Python 工具重载后执行 --version 成功: " + $tldrOut.Trim())

    # ============================================================
    # 测试五：Node.js 开源项目 (http-party/http-server) + HTTP 服务真实响应
    # ============================================================
    Write-Host "=== Test 5: Node.js Project (http-party/http-server) ==="
    $nodeRepo = $api.FetchRepoMetadata("http-party", "http-server", "", $cts.Token)
    $nodeAna = $analyzer.Analyze($nodeRepo, $cats, $settings)
    $nodeRes = $engine.Deploy($nodeAna, $nodeAna.SuggestedCategoryId, $nodeAna.SuggestedCategoryName, $settings, $cts.Token, $null)
    if (-not $nodeRes.IsSuccess) { throw "Node.js 项目部署失败: $($nodeRes.ErrorMessage)" }
    $nodeModules = Join-Path $nodeRes.Tool.InstallDirectory "src\node_modules"
    if (-not (Test-Path $nodeModules) -or -not (Test-Path $nodeRes.Tool.TargetPath)) {
        throw "Node.js node_modules 或启动脚本缺失"
    }
    Write-Host ("[PASS] Node.js 依赖安装与启动脚本生成成功: " + $nodeRes.Tool.TargetPath)

    # 启动 http-server 并探测端口真实 HTTP 200 响应
    $testPort = 18923
    $srvPsi = New-Object System.Diagnostics.ProcessStartInfo
    $srvPsi.FileName = "cmd.exe"
    $srvPsi.Arguments = "/c `"`"$($nodeRes.Tool.TargetPath)`" -p $testPort`""
    $srvPsi.WorkingDirectory = $nodeRes.Tool.WorkingDirectory
    $srvPsi.UseShellExecute = $false
    $srvPsi.CreateNoWindow = $true
    $srvProc = [System.Diagnostics.Process]::Start($srvPsi)
    try {
        Start-Sleep -Seconds 3
        $httpResp = Invoke-WebRequest -Uri "http://127.0.0.1:$testPort/" -UseBasicParsing -TimeoutSec 5
        if ($httpResp.StatusCode -ne 200) { throw "HTTP 状态码异常: $($httpResp.StatusCode)" }
        Write-Host ("[PASS] Node.js Web 服务启动并真实响应 HTTP 200 OK (长度=$($httpResp.Content.Length) bytes)")
    }
    finally {
        try { taskkill /PID $srvProc.Id /T /F 2>&1 | Out-Null } catch {}
    }

    Write-Host "ALL_ECOSYSTEM_E2E_PASSED"
}
finally {
    if (Test-Path $ecoRoot) { Remove-Item -Path $ecoRoot -Recurse -Force -ErrorAction SilentlyContinue }
}
