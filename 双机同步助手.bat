@echo off
chcp 65001 >nul
title 个人桌面工具箱 - 双机协作一键同步助手
cd /d "%~dp0"

:menu
cls
echo ============================================================
echo        个人桌面工具箱 · 双机分工开发同步助手
echo ============================================================
echo 当前所在分支：
git branch --show-current
echo.
echo 当前改动状态：
git status --short
echo ============================================================
echo   [1] 拉取另一台电脑已合入主干(main)的最新更新到当前分支
echo   [2] 提交并推送当前分支的代码到 GitHub
echo   [3] 切换或新建专属功能分支（例如 feat/pc-a、feat/pc-b）
echo   [4] 将当前分支合并到主干(main)并推送（发布给另一台电脑）
echo   [5] 查看最近 10 条提交记录
echo   [0] 退出
echo ============================================================
set /p choice=请输入选项编号后回车：

if "%choice%"=="1" goto sync_main
if "%choice%"=="2" goto commit_push
if "%choice%"=="3" goto switch_branch
if "%choice%"=="4" goto merge_to_main
if "%choice%"=="5" goto show_log
if "%choice%"=="0" exit /b 0
goto menu

:sync_main
echo.
echo 正在从 GitHub 拉取最新主干代码并合并到当前分支...
git fetch origin
git merge origin/main
if errorlevel 1 (
    echo [提示] 存在代码冲突，请按提示解决冲突后再提交。
) else (
    echo [完成] 已成功同步主干最新更新！
)
pause
goto menu

:commit_push
echo.
set /p msg=请输入本次更新的功能说明（中文即可）：
if "%msg%"=="" set msg=日常功能更新
git add .
git commit -m "%msg%"
git push -u origin HEAD
if errorlevel 1 (
    echo [提示] 推送未完成，请检查网络或先执行选项 [1] 拉取更新。
) else (
    echo [完成] 已成功推送到 GitHub！
)
pause
goto menu

:switch_branch
echo.
echo 当前已有分支：
git branch -a
echo.
set /p br=请输入要切换或新建的分支名（如 feat/pc-a）：
if "%br%"=="" goto menu
git checkout %br% 2>nul
if errorlevel 1 (
    echo 分支不存在，正在从最新 main 创建新分支 %br% ...
    git fetch origin 2>nul
    git checkout -b %br%
)
pause
goto menu

:merge_to_main
echo.
for /f "delims=" %%i in ('git branch --show-current') do set curbr=%%i
if "%curbr%"=="main" (
    echo 您当前已经在 main 分支，直接执行推送：
    git pull origin main
    git push origin main
    pause
    goto menu
)
echo 即将把分支 [%curbr%] 合并到 main 并推送到 GitHub...
git checkout main
if errorlevel 1 pause & goto menu
git pull origin main
git merge %curbr%
if errorlevel 1 (
    echo [提示] 合并出现冲突，请解决冲突后手动提交。
    pause
    goto menu
)
git push origin main
git checkout %curbr%
echo [完成] 已合并到 main 并推送，另一台电脑选 [1] 即可拿到您的新功能！
pause
goto menu

:show_log
echo.
git log --oneline --graph --decorate -n 10
echo.
pause
goto menu
