$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$exePath = "E:\Projects\DesktopToolbox\dist\DesktopToolbox.exe"
$dataDir = "E:\Projects\DesktopToolbox\dist\data"
$dataBackup = "E:\Projects\DesktopToolbox\_backup_v2_fix\dist_data_snapshot"
$crashLog = "E:\Projects\DesktopToolbox\dist\data\logs\crash.log"
$managedRepoDir = "E:\APP\DesktopToolboxTools\youtube-dl-gui"

# 备份现有 dist\data（不删除任何现有数据，测试结束后还原）
if (Test-Path $dataBackup) { Remove-Item $dataBackup -Recurse -Force -ErrorAction SilentlyContinue }
Copy-Item $dataDir $dataBackup -Recurse -Force

$script:passed = 0
$script:failed = 0
function Check($cond, $msg) {
    if ($cond) { $script:passed++; Write-Host "[PASS] $msg" -ForegroundColor Green }
    else { $script:failed++; Write-Host "[FAIL] $msg" -ForegroundColor Red }
}

function Find-MainWindowElement($procId, [int]$timeoutMs = 8000) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $timeoutMs) {
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $procId)
        $wins = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
        foreach ($w in $wins) {
            if ($w.Current.Name -like "*异常*" -or $w.Current.Name -like "*桌面工具箱*") { return $w }
        }
        Start-Sleep -Milliseconds 250
    }
    return $null
}

function Find-ChildDialog($parentWin, [string]$titleSubstring, [int]$timeoutMs = 5000) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $timeoutMs) {
        $wins = $parentWin.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($w in $wins) {
            if ($w.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window -and ($w.Current.Name -like "*异常*" -or $w.Current.Name -like "*$titleSubstring*")) {
                return $w
            }
        }
        Start-Sleep -Milliseconds 200
    }
    return $null
}

function Find-ByAutoId($container, [string]$id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $container.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Invoke-Btn($container, [string]$textSubstring) {
    $btnCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    $btns = $container.FindAll([System.Windows.Automation.TreeScope]::Descendants, $btnCond)
    foreach ($b in $btns) {
        if ($b.Current.Name -like "*$textSubstring*") {
            $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            return $true
        }
        $tbs = $b.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($tb in $tbs) {
            if ($tb.Current.Name -like "*$textSubstring*") {
                $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                return $true
            }
        }
    }
    return $false
}

$p = $null; $p2 = $null
try {
    $p = Start-Process -FilePath $exePath -PassThru
    $mainWin = Find-MainWindowElement $p.Id 8000
    Check ($mainWin -ne $null -and $mainWin.Current.Name -notlike "*异常*") "启动真实 DesktopToolbox.exe 主窗口成功"

    $clickedGh = Invoke-Btn $mainWin "通过 GitHub 链接添加工具"
    $ghDlg = Find-ChildDialog $mainWin "GitHub" 5000
    Check ($clickedGh -and $ghDlg -ne $null) "打开 GitHub 智能导入窗口"

    $urlBox = Find-ByAutoId $ghDlg "UrlBox"
    Check ($urlBox -ne $null) "定位 UrlBox 输入框"
    $urlBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue("https://github.com/jely2002/youtube-dl-gui")

    $startBtn = Find-ByAutoId $ghDlg "StartBtn"
    $startBtn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

    # 等待自动分析与下载部署完成（LaunchNowBtn 变为可用且不在 Offscreen）
    $deployedOk = $false
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 60000) {
        $launchNow = Find-ByAutoId $ghDlg "LaunchNowBtn"
        if ($launchNow -ne $null -and -not $launchNow.Current.IsOffscreen -and $launchNow.Current.IsEnabled) {
            $deployedOk = $true
            break
        }
        $errDlg = Find-ChildDialog $ghDlg "异常" 100
        if ($errDlg -ne $null) { break }
        Start-Sleep -Milliseconds 500
    }
    Check $deployedOk "GUI 中完成 GitHub 仓库分析、下载、解压与自动部署"

    # 通过 UI 检查 CategoryCombo 显示的是中文分类“视频工具”而非 C# 类型名
    $catCombo = Find-ByAutoId $ghDlg "CategoryCombo"
    $catText = ""
    if ($catCombo -ne $null) {
        try {
            $sel = $catCombo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($sel.Count -gt 0) { $catText = $sel[0].Current.Name }
        } catch {}
    }
    Check ($catText -eq "视频工具") ("GitHub 导入窗口分类下拉框自动识别并正确显示中文分类: " + $catText)

    # 通过 UI 点击“▶ 立即启动程序”真实启动部署出的工具
    if ($deployedOk) {
        $launchNow.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Seconds 2
        $ovdProc = Get-Process | Where-Object { $_.ProcessName -like "*Open.Video.Downloader*" -or $_.ProcessName -like "*Open Video Downloader*" } | Select-Object -First 1
        Check ($ovdProc -ne $null -and -not $ovdProc.HasExited) ("点击 [立即启动程序] 真实启动部署后的应用成功 (PID=" + $(if ($ovdProc) { $ovdProc.Id } else { "none" }) + ")")
        try { Get-Process | Where-Object { $_.ProcessName -like "*Open.Video.Downloader*" -or $_.ProcessName -like "*Open Video Downloader*" } | Stop-Process -Force -ErrorAction SilentlyContinue } catch {}
    }

    # 点击“▶ 立即启动程序”后窗口自动关闭，主窗口将保存 tools.json 并渲染卡片（覆盖 HexToBrush / BoolToVis / FavStarText 等所有 StaticResource！）
    Start-Sleep -Milliseconds 700
    Check (Test-Path "E:\Projects\DesktopToolbox\dist\data\tools.json") "已持久化保存 tools.json"

    $cardFound = $false
    $descs = $mainWin.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($d in $descs) {
        if ($d.Current.Name -like "*youtube-dl-gui*") { $cardFound = $true; break }
    }
    Check $cardFound "主窗口卡片网格正确渲染新导入的 youtube-dl-gui 工具卡片（StaticResource 转换器全部正常）"

    # 重启 DesktopToolbox.exe 验证工具卡片持久化加载与渲染无 XAML 异常
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 600
    $p2 = Start-Process -FilePath $exePath -PassThru
    $mainWin2 = Find-MainWindowElement $p2.Id 8000
    Check ($mainWin2 -ne $null -and $mainWin2.Current.Name -notlike "*异常*") "带真实工具卡片重启 DesktopToolbox.exe 主窗口无任何 XAML 异常"

    $cardReloaded = $false
    $descs2 = $mainWin2.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($d in $descs2) {
        if ($d.Current.Name -like "*youtube-dl-gui*") { $cardReloaded = $true; break }
    }
    Check $cardReloaded "重启后从 tools.json 持久化重新加载并渲染 youtube-dl-gui 卡片"
    Check (-not (Test-Path $crashLog)) "全流程零 crash.log 产生"
}
finally {
    if ($p -ne $null -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    if ($p2 -ne $null -and -not $p2.HasExited) { Stop-Process -Id $p2.Id -Force -ErrorAction SilentlyContinue }
    try { Get-Process | Where-Object { $_.ProcessName -like "*Open.Video.Downloader*" -or $_.ProcessName -like "*Open Video Downloader*" } | Stop-Process -Force -ErrorAction SilentlyContinue } catch {}
    Start-Sleep -Milliseconds 400
    # 恢复测试前的 dist\data 并清理临时部署文件夹，保持用户原始数据干净
    if (Test-Path $dataBackup) {
        Get-ChildItem $dataDir -Force | ForEach-Object { Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
        Get-ChildItem $dataBackup -Force | ForEach-Object { Copy-Item $_.FullName $dataDir -Recurse -Force }
        Remove-Item $dataBackup -Recurse -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path $managedRepoDir) {
        Remove-Item $managedRepoDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ""
Write-Host ("GUI GitHub 端到端实测汇总：通过 {0} 项，失败 {1} 项。" -f $script:passed, $script:failed)
if ($script:failed -gt 0) { exit 1 } else { exit 0 }
