param(
    [string]$Phase = "all"
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

[System.Reflection.Assembly]::LoadFrom("E:\Projects\DesktopToolbox\dist\DesktopToolbox.exe") | Out-Null

$e2eRoot = "E:\APP\DesktopToolboxTools_E2ETest"
$dataDir = Join-Path $e2eRoot "_data"

if ($Phase -eq "all" -or $Phase -eq "init" -or $Phase -eq "win") {
    if (Test-Path $e2eRoot) {
        Remove-Item $e2eRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    New-Item -ItemType Directory -Force -Path $e2eRoot | Out-Null
    New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
}

$settings = New-Object DesktopToolbox.Models.AppSettings
$settings.ManagedToolsRootDirectory = $e2eRoot
$settings.PythonEnvironments = [DesktopToolbox.Services.PythonEnvService]::DiscoverLocalEnvironments()
$nodeInfo = [DesktopToolbox.Services.NodeEnvService]::DiscoverToolchain($settings)

$api = New-Object DesktopToolbox.Services.GitHubApiService
$analyzer = New-Object DesktopToolbox.Services.ProjectAnalyzerService($api)
$engine = New-Object DesktopToolbox.Services.DeploymentEngine
$launcher = New-Object DesktopToolbox.Services.ToolLauncherService
$store = New-Object DesktopToolbox.Services.DataStoreService($dataDir)
$cats = $store.LoadCategories()
$ct = [System.Threading.CancellationToken]::None

$script:passed = 0
$script:failed = 0

function Check($cond, $msg) {
    if ($cond) {
        $script:passed++
        Write-Host "[PASS] $msg" -ForegroundColor Green
    } else {
        $script:failed++
        Write-Host "[FAIL] $msg" -ForegroundColor Red
    }
}

$progressHandler = $null

if ($Phase -eq "all" -or $Phase -eq "win") {
    Write-Host "=== E2E 1: Windows 便携包仓库 https://github.com/jely2002/youtube-dl-gui ==="
    $o1 = $null; $r1 = $null
    Check ([DesktopToolbox.Services.GitHubApiService]::TryParseRepoUrl("https://github.com/jely2002/youtube-dl-gui", [ref]$o1, [ref]$r1)) "E2E-1 URL 解析"
    $repo1 = $api.FetchRepoMetadata($o1, $r1, "", $ct)
    $ana1 = $analyzer.Analyze($repo1, $cats, $settings)
    Check ($ana1.CanAutoDeploy -and $ana1.ProjectKind -eq [DesktopToolbox.Models.ProjectKind]::WindowsBinaryRelease) "E2E-1 识别为 WindowsBinaryRelease 且可自动部署"
    Check ($ana1.SelectedAsset -ne $null -and $ana1.SelectedAsset.Name -like "*portable*.zip") ("E2E-1 命中便携版 ZIP: " + $(if ($ana1.SelectedAsset) { $ana1.SelectedAsset.Name } else { "" }))

    $dep1 = $engine.Deploy($ana1, $ana1.SuggestedCategoryId, $ana1.SuggestedCategoryName, $settings, $ct, $progressHandler)
    Check ($dep1.IsSuccess -and $dep1.Tool -ne $null) ("E2E-1 部署成功" + $(if (-not $dep1.IsSuccess) { ": " + $dep1.ErrorMessage } else { "" }))
    if ($dep1.IsSuccess) {
        $t1 = $dep1.Tool
        Check (Test-Path $t1.TargetPath) ("E2E-1 启动目标 EXE 存在: " + $t1.TargetPath)
        Check (Test-Path (Join-Path $t1.InstallDirectory ".toolbox_manifest.json")) "E2E-1 生成 .toolbox_manifest.json 清单"
        $tools = $store.LoadTools()
        $tools.Add($t1)
        $store.SaveTools($tools)
    }
}

if ($Phase -eq "all" -or $Phase -eq "py") {
    Write-Host ""
    Write-Host "=== E2E 2: Python 仓库 https://github.com/tldr-pages/tldr-python-client ==="
    $o2 = $null; $r2 = $null
    Check ([DesktopToolbox.Services.GitHubApiService]::TryParseRepoUrl("https://github.com/tldr-pages/tldr-python-client", [ref]$o2, [ref]$r2)) "E2E-2 URL 解析"
    $repo2 = $api.FetchRepoMetadata($o2, $r2, "", $ct)
    $ana2 = $analyzer.Analyze($repo2, $cats, $settings)
    Check ($ana2.CanAutoDeploy -and $ana2.ProjectKind -eq [DesktopToolbox.Models.ProjectKind]::PythonProject) "E2E-2 识别为 PythonProject 且可自动部署"

    $dep2 = $engine.Deploy($ana2, $ana2.SuggestedCategoryId, $ana2.SuggestedCategoryName, $settings, $ct, $progressHandler)
    Check ($dep2.IsSuccess -and $dep2.Tool -ne $null) ("E2E-2 部署成功" + $(if (-not $dep2.IsSuccess) { ": " + $dep2.ErrorMessage } else { "" }))
    if ($dep2.IsSuccess) {
        $t2 = $dep2.Tool
        $venvPy = Join-Path $t2.InstallDirectory ".venv\Scripts\python.exe"
        Check (Test-Path $venvPy) ("E2E-2 创建了独立虚拟环境解释器: " + $venvPy)
        Check ($t2.PythonEnvId -eq $venvPy) "E2E-2 工具配置绑定到项目独立 .venv Python"
        Check (Test-Path $t2.TargetPath) ("E2E-2 Python 启动目标存在: " + $t2.TargetPath)
        $t2.Arguments = "--version"
        $tools = $store.LoadTools()
        $tools.Add($t2)
        $store.SaveTools($tools)
    }
}

if ($Phase -eq "all" -or $Phase -eq "node") {
    Write-Host ""
    Write-Host "=== E2E 3: Node.js 仓库 https://github.com/http-party/http-server ==="
    $o3 = $null; $r3 = $null
    Check ([DesktopToolbox.Services.GitHubApiService]::TryParseRepoUrl("https://github.com/http-party/http-server", [ref]$o3, [ref]$r3)) "E2E-3 URL 解析"
    $repo3 = $api.FetchRepoMetadata($o3, $r3, "", $ct)
    $ana3 = $analyzer.Analyze($repo3, $cats, $settings)
    Check ($ana3.CanAutoDeploy -and $ana3.ProjectKind -eq [DesktopToolbox.Models.ProjectKind]::NodeJsProject) "E2E-3 识别为 NodeJsProject 且可自动部署"
    Check ($ana3.SuggestedCategoryId -eq "cat_network") ("E2E-3 分类规则准确识别为网络工具: " + $ana3.SuggestedCategoryName)

    $dep3 = $engine.Deploy($ana3, $ana3.SuggestedCategoryId, $ana3.SuggestedCategoryName, $settings, $ct, $progressHandler)
    Check ($dep3.IsSuccess -and $dep3.Tool -ne $null) ("E2E-3 部署成功" + $(if (-not $dep3.IsSuccess) { ": " + $dep3.ErrorMessage } else { "" }))
    if ($dep3.IsSuccess) {
        $t3 = $dep3.Tool
        Check (Test-Path $t3.TargetPath) ("E2E-3 launch_toolbox.bat 生成成功: " + $t3.TargetPath)
        Check (Test-Path (Join-Path $t3.WorkingDirectory "node_modules")) "E2E-3 依赖已安装到项目目录 node_modules"
        $tools = $store.LoadTools()
        $tools.Add($t3)
        $store.SaveTools($tools)
    }
}

if ($Phase -eq "all" -or $Phase -eq "verify") {
    Write-Host ""
    Write-Host "=== 持久化保存与模拟重启重载 + 真实启动验证 ==="
    try {
        $storeRestarted = New-Object DesktopToolbox.Services.DataStoreService($dataDir)
        $reloaded = $storeRestarted.LoadTools()
        Check ($reloaded.Count -eq 3) ("模拟重启后成功读取全部 {0} 个已部署工具" -f $reloaded.Count)

        foreach ($rt in $reloaded) {
            $rt.RefreshPathStatus()
            Check (-not $rt.IsPathBroken) ("重启后路径状态正常: " + $rt.Name)

            $err = $null
            $plan = $launcher.BuildPlan($rt, $settings, [ref]$err)
            Check ($plan -ne $null) ("重启后构建启动计划成功: " + $rt.Name)

            if ($rt.GitHubRepo -eq "jely2002/youtube-dl-gui") {
                $out1 = $launcher.Launch($rt, $plan, $null)
                Check ($out1.IsSuccess) ("Windows 应用经 ToolLauncherService 启动成功: " + $out1.LogEntry.Status)
                Start-Sleep -Seconds 2
                $guiProc = Get-Process | Where-Object { $_.ProcessName -like "*Open.Video.Downloader*" -or $_.ProcessName -like "*Open Video Downloader*" } | Select-Object -First 1
                Check ($guiProc -ne $null -and -not $guiProc.HasExited) ("Windows 桌面应用真实进程存活验证 (PID=" + $(if ($guiProc) { $guiProc.Id } else { "none" }) + ")")
                try { Get-Process | Where-Object { $_.ProcessName -like "*Open.Video.Downloader*" -or $_.ProcessName -like "*Open Video Downloader*" } | Stop-Process -Force -ErrorAction SilentlyContinue } catch {}
            }
            elseif ($rt.GitHubRepo -eq "tldr-pages/tldr-python-client") {
                $out2 = $launcher.Launch($rt, $plan, $null)
                Check ($out2.IsSuccess) ("Python 工具经 ToolLauncherService 启动成功: " + $out2.LogEntry.Status)

                $psi = New-Object System.Diagnostics.ProcessStartInfo
                $psi.FileName = $plan.FileName
                $psi.Arguments = $plan.Arguments
                $psi.WorkingDirectory = $plan.WorkingDirectory
                $psi.UseShellExecute = $false
                $psi.RedirectStandardOutput = $true
                $psi.RedirectStandardError = $true
                $psi.CreateNoWindow = $true
                $proc = [System.Diagnostics.Process]::Start($psi)
                $stdout = $proc.StandardOutput.ReadToEnd()
                $stderr = $proc.StandardError.ReadToEnd()
                $proc.WaitForExit(10000) | Out-Null
                Check ($proc.ExitCode -eq 0 -and ($stdout + $stderr) -match "tldr") ("Python 独立 venv 运行输出验证通过: " + ($stdout + $stderr).Trim())
            }
            elseif ($rt.GitHubRepo -eq "http-party/http-server") {
                $psi3 = New-Object System.Diagnostics.ProcessStartInfo
                $psi3.FileName = "cmd.exe"
                $psi3.Arguments = '/c ""' + $rt.TargetPath + '" -p 18923 --silent"'
                $psi3.WorkingDirectory = $rt.WorkingDirectory
                $psi3.UseShellExecute = $false
                $psi3.CreateNoWindow = $true
                $srvProc = [System.Diagnostics.Process]::Start($psi3)
                $httpOk = $false
                for ($w = 0; $w -lt 12; $w++) {
                    Start-Sleep -Milliseconds 600
                    try {
                        $resp = Invoke-WebRequest -Uri "http://127.0.0.1:18923/" -UseBasicParsing -TimeoutSec 2
                        if ($resp.StatusCode -eq 200) { $httpOk = $true; break }
                    } catch {}
                }
                Check $httpOk "Node.js http-server 经 launch_toolbox.bat 启动并响应 HTTP 200"
                try { taskkill /PID $srvProc.Id /T /F | Out-Null } catch {}
            }
        }

        if ($reloaded.Count -gt 0) {
            $updSvc = New-Object DesktopToolbox.Services.UpdateAndRepairService
            $updRes = $updSvc.CheckForUpdate($reloaded[0], $settings)
            Check ($updRes.Success) ("检查更新接口正常 (" + $updRes.CurrentVersion + " vs " + $updRes.LatestVersion + ")")

            $umsg = $null
            $uok = [DesktopToolbox.Services.UpdateAndRepairService]::SafeUninstallManagedTool($reloaded[0], $settings, [ref]$umsg)
            Check ($uok -and (-not (Test-Path $reloaded[0].InstallDirectory))) ("安全卸载托管目录成功: " + $umsg)
        }
    }
    finally {
        Write-Host ("清理 E2E 临时测试目录: " + $e2eRoot)
        if (Test-Path $e2eRoot) {
            Remove-Item $e2eRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

Write-Host ""
Write-Host ("=== E2E 汇总 ($Phase)：通过 {0} 项，失败 {1} 项 ===" -f $script:passed, $script:failed)
if ($script:failed -gt 0) { exit 1 } else { exit 0 }
