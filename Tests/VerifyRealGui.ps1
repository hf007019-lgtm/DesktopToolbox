$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$exePath = "E:\Projects\DesktopToolbox\dist\DesktopToolbox.exe"
$crashLog = "E:\Projects\DesktopToolbox\dist\data\logs\crash.log"
if (Test-Path $crashLog) {
    Remove-Item $crashLog -Force -ErrorAction SilentlyContinue
}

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

function Find-MainWindowElement($procId, [int]$timeoutMs = 8000) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $timeoutMs) {
        $cond = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $procId)
        $wins = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
        foreach ($w in $wins) {
            if ($w.Current.Name -like "*异常*" -or $w.Current.Name -like "*错误*") {
                return $w
            }
            if ($w.Current.Name -like "*桌面工具箱*") {
                return $w
            }
        }
        Start-Sleep -Milliseconds 250
    }
    return $null
}

function Find-ChildDialog($parentWin, [string]$titleSubstring, [int]$timeoutMs = 5000) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $timeoutMs) {
        $wins = $parentWin.FindAll([System.Windows.Automation.TreeScope]::Children,
            [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($w in $wins) {
            if ($w.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window) {
                if ($w.Current.Name -like "*异常*" -or $w.Current.Name -like "*$titleSubstring*") {
                    return $w
                }
            }
        }
        Start-Sleep -Milliseconds 200
    }
    return $null
}

function Invoke-ButtonByText($container, [string]$textSubstring) {
    $btnCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $btns = $container.FindAll([System.Windows.Automation.TreeScope]::Descendants, $btnCond)
    foreach ($b in $btns) {
        if ($b.Current.Name -like "*$textSubstring*") {
            $pat = $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $pat.Invoke()
            return $true
        }
        $tbs = $b.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($tb in $tbs) {
            if ($tb.Current.Name -like "*$textSubstring*") {
                $pat = $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
                $pat.Invoke()
                return $true
            }
        }
    }
    return $false
}

function Invoke-ButtonByAutomationId($container, [string]$autoId) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $autoId)
    $el = $container.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($el -eq $null) { return $false }
    $pat = $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $pat.Invoke()
    return $true
}

function Close-WindowElement($winEl) {
    if ($winEl -eq $null) { return }
    try {
        $wp = $winEl.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
        $wp.Close()
    } catch {}
}

$p = $null
$p2 = $null
try {
    # 1. 启动真实 DesktopToolbox.exe，验证主窗口正常显示且无异常弹窗
    $p = Start-Process -FilePath $exePath -PassThru
    $mainWin = Find-MainWindowElement $p.Id 8000
    Check ($mainWin -ne $null) "1. 真实启动 DesktopToolbox.exe 成功并找到主窗口"
    if ($mainWin -ne $null) {
        Check ($mainWin.Current.Name -notlike "*异常*" -and $mainWin.Current.Name -like "*工具箱*") ("主窗口标题正常: " + $mainWin.Current.Name)

        # 检查主窗口左侧分类列表确实加载了中文分类名称
        $catBoxCond = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "CategoryListBox")
        $catBox = $mainWin.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $catBoxCond)
        $hasChineseCategory = $false
        if ($catBox -ne $null) {
            $texts = $catBox.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
            foreach ($tx in $texts) {
                if ($tx.Current.Name -eq "开发工具" -or $tx.Current.Name -eq "AI 工具") { $hasChineseCategory = $true; break }
            }
        }
        Check $hasChineseCategory "主窗口侧边栏正常显示中文分类名称"

        # 3 & 2. 打开“添加新工具”窗口并检查分类下拉框展示中文名称（不是 CategoryItem）
        $clickedAdd = Invoke-ButtonByText $mainWin "本地添加"
        Check $clickedAdd "点击 [本地添加] 按钮"
        $addDlg = Find-ChildDialog $mainWin "工具" 5000
        Check ($addDlg -ne $null -and $addDlg.Current.Name -notlike "*异常*") ("3. [添加新工具] 窗口正常打开: " + $(if ($addDlg) { $addDlg.Current.Name } else { "<null>" }))
        if ($addDlg -ne $null) {
            $comboCond = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "CategoryCombo")
            $comboEl = $addDlg.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $comboCond)
            Check ($comboEl -ne $null) "找到分类下拉框 CategoryCombo"
            if ($comboEl -ne $null) {
                try {
                    $exp = $comboEl.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
                    $exp.Expand()
                    Start-Sleep -Milliseconds 300
                } catch {}
                $valStr = ""
                try {
                    $selPat = $comboEl.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern)
                    $selItems = $selPat.Current.GetSelection()
                    if ($selItems.Count -gt 0) {
                        $valStr = $selItems[0].Current.Name
                        if ([string]::IsNullOrWhiteSpace($valStr) -or $valStr -like "*CategoryItem*") {
                            $innerTexts = $selItems[0].FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
                            foreach ($it in $innerTexts) {
                                if (-not [string]::IsNullOrWhiteSpace($it.Current.Name)) { $valStr = $it.Current.Name; break }
                            }
                        }
                    }
                } catch {}
                try { $exp.Collapse() } catch {}
                Check (-not [string]::IsNullOrWhiteSpace($valStr) -and $valStr -notlike "*CategoryItem*") ("2. 分类下拉框实际展示名称正确: " + $valStr)
            }
            Close-WindowElement $addDlg
            Start-Sleep -Milliseconds 300
        }

        # 4. 打开“通过 GitHub 链接添加工具”窗口
        $clickedGh = Invoke-ButtonByText $mainWin "通过 GitHub 链接添加工具"
        Check $clickedGh "点击 [通过 GitHub 链接添加工具] 按钮"
        $ghDlg = Find-ChildDialog $mainWin "GitHub" 5000
        Check ($ghDlg -ne $null -and $ghDlg.Current.Name -notlike "*异常*") ("4. [通过 GitHub 链接添加工具] 窗口正常打开: " + $(if ($ghDlg) { $ghDlg.Current.Name } else { "<null>" }))
        if ($ghDlg -ne $null) {
            Close-WindowElement $ghDlg
            Start-Sleep -Milliseconds 300
        }

        # 5a. 打开“设置与数据管理”窗口
        $clickedSet = Invoke-ButtonByText $mainWin "设置与数据管理"
        Check $clickedSet "点击 [设置与数据管理] 按钮"
        $setDlg = Find-ChildDialog $mainWin "设置" 5000
        Check ($setDlg -ne $null -and $setDlg.Current.Name -notlike "*异常*") ("5a. [设置] 窗口正常打开: " + $(if ($setDlg) { $setDlg.Current.Name } else { "<null>" }))
        if ($setDlg -ne $null) {
            Close-WindowElement $setDlg
            Start-Sleep -Milliseconds 300
        }

        # 5b. 打开“运行日志与诊断”窗口
        $clickedLog = Invoke-ButtonByText $mainWin "运行日志与诊断"
        Check $clickedLog "点击 [运行日志与诊断] 按钮"
        $logDlg = Find-ChildDialog $mainWin "日志" 5000
        Check ($logDlg -ne $null -and $logDlg.Current.Name -notlike "*异常*") ("5b. [日志] 窗口正常打开: " + $(if ($logDlg) { $logDlg.Current.Name } else { "<null>" }))
        if ($logDlg -ne $null) {
            Close-WindowElement $logDlg
            Start-Sleep -Milliseconds 300
        }

        # 6. 切换浅色主题 -> 再切回深色主题
        $toggled1 = Invoke-ButtonByAutomationId $mainWin "ThemeToggleBtn"
        Start-Sleep -Milliseconds 400
        $errCheck1 = Find-ChildDialog $mainWin "异常" 400
        Check ($toggled1 -and $errCheck1 -eq $null) "6a. 切换浅色主题无任何界面异常"

        $toggled2 = Invoke-ButtonByAutomationId $mainWin "ThemeToggleBtn"
        Start-Sleep -Milliseconds 400
        $errCheck2 = Find-ChildDialog $mainWin "异常" 400
        Check ($toggled2 -and $errCheck2 -eq $null) "6b. 切回深色主题无任何界面异常"
    }

    # 7. 关闭后重新启动
    if ($p -ne $null -and -not $p.HasExited) {
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 500
    }
    $p2 = Start-Process -FilePath $exePath -PassThru
    $mainWin2 = Find-MainWindowElement $p2.Id 8000
    Check ($mainWin2 -ne $null -and $mainWin2.Current.Name -notlike "*异常*") ("7. 关闭后重新启动主窗口正常显示: " + $(if ($mainWin2) { $mainWin2.Current.Name } else { "<null>" }))
    Check (-not (Test-Path $crashLog)) "启动/交互/切换主题/重启全过程零 crash.log 产生"
}
finally {
    if ($p -ne $null -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    if ($p2 -ne $null -and -not $p2.HasExited) { Stop-Process -Id $p2.Id -Force -ErrorAction SilentlyContinue }
}

Write-Host ""
Write-Host ("真实 GUI 测试汇总：通过 {0} 项，失败 {1} 项。" -f $script:passed, $script:failed)
if ($script:failed -gt 0) { exit 1 } else { exit 0 }
