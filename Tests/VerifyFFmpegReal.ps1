$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
[System.Reflection.Assembly]::LoadFrom("E:\Projects\DesktopToolbox\dist\DesktopToolbox.exe") | Out-Null

$ffmpegExe = "E:\APP\DesktopToolboxTools\FFmpeg-Builds\app\bin\ffmpeg.exe"
if (-not (Test-Path $ffmpegExe)) {
    throw "未找到测试所需 FFmpeg：$ffmpegExe"
}

$workDir = Join-Path "E:\Projects\DesktopToolbox\obj" ("FFmpegRealTest_" + [Guid]::NewGuid().ToString("N").Substring(0, 6))
New-Item -ItemType Directory -Force -Path $workDir | Out-Null

try {
    $tool = New-Object DesktopToolbox.Models.ToolItem
    $tool.Id = "test_ffmpeg"
    $tool.Name = "FFmpeg-Builds"
    $tool.GitHubRepo = "FFmpeg-Builds/FFmpeg-Builds"
    $tool.ToolType = [DesktopToolbox.Models.ToolType]::Executable
    $tool.TargetPath = $ffmpegExe
    $tool.WorkingDirectory = Split-Path $ffmpegExe -Parent

    # 1. 适配器形态识别与 ffmpeg -version 能力校验
    $adapter = [DesktopToolbox.Services.ToolAdapterRegistry]::FindForTool($tool)
    $stage = [DesktopToolbox.Models.VerificationStage]::None
    $summary = ""
    $ver = ""
    $ok = $adapter.VerifyAfterDeploy($tool, (New-Object DesktopToolbox.Models.AppSettings), [ref]$stage, [ref]$summary, [ref]$ver)
    if (-not $ok -or $tool.BehaviorKind -ne [DesktopToolbox.Models.ToolBehaviorKind]::CliCommandLine) {
        throw "FFmpegAdapter 验证失败: $summary"
    }
    Write-Host "[PASS] FFmpegAdapter 识别 CliCommandLine 与版本验证通过: $ver"

    # 2. 生成真实测试视频 test_input.mp4 与透明变速动图 test_anim.gif
    $testMp4 = Join-Path $workDir "test_input.mp4"
    $p = Start-Process -FilePath $ffmpegExe -ArgumentList "-y -f lavfi -i testsrc=duration=1.5:size=160x120:rate=12 -c:v libx264 -pix_fmt yuv420p `"$testMp4`"" -NoNewWindow -Wait -PassThru
    if ($p.ExitCode -ne 0 -or -not (Test-Path $testMp4)) { throw "生成测试 MP4 失败" }
    Write-Host "[PASS] 生成真实测试视频 test_input.mp4 ($( (Get-Item $testMp4).Length ) bytes)"

    # 生成 4 张带透明通道 PNG (其中文件名特意包含 1, 2, 10 以测试自然排序)
    Add-Type -AssemblyName System.Drawing
    $pngSrcDir = Join-Path $workDir "src_pngs"
    New-Item -ItemType Directory -Force -Path $pngSrcDir | Out-Null
    $names = @("sprite_10.png", "sprite_2.png", "sprite_1.png", "sprite_3.png")
    $colors = @(
        [System.Drawing.Color]::FromArgb(230, 59, 130, 246),
        [System.Drawing.Color]::FromArgb(230, 16, 185, 129),
        [System.Drawing.Color]::FromArgb(230, 245, 158, 11),
        [System.Drawing.Color]::FromArgb(230, 236, 72, 153)
    )
    for ($i = 0; $i -lt 4; $i++) {
        $bmp = New-Object System.Drawing.Bitmap 96, 96, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.Clear([System.Drawing.Color]::Transparent)
        $brush = New-Object System.Drawing.SolidBrush $colors[$i]
        $g.FillEllipse($brush, (10 + $i * 6), 14, 56, 56)
        $brush.Dispose()
        $g.Dispose()
        $bmp.Save((Join-Path $pngSrcDir $names[$i]), [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
    }

    # 自然排序检查: sprite_1, sprite_2, sprite_3, sprite_10
    $rawFiles = (Get-ChildItem $pngSrcDir -Filter "*.png" | ForEach-Object { $_.FullName })
    $sorted = [DesktopToolbox.Views.FFmpegStudioWindow]::NaturalSortPaths([string[]]$rawFiles)
    $sortedNames = ($sorted | ForEach-Object { [System.IO.Path]::GetFileName($_) }) -join ","
    if ($sortedNames -ne "sprite_1.png,sprite_2.png,sprite_3.png,sprite_10.png") {
        throw "自然排序结果错误: $sortedNames"
    }
    Write-Host "[PASS] PNG 自然排序正确: $sortedNames"

    # 3. 视频提取 PNG 序列帧
    $vidFramesDir = Join-Path $workDir "vid_frames"
    New-Item -ItemType Directory -Force -Path $vidFramesDir | Out-Null
    $extractArgs = [DesktopToolbox.Views.FFmpegStudioWindow]::BuildVideoExtractArguments(
        $testMp4, $vidFramesDir, $true, "00:00:00", "00:00:01", "fps", 4, $false, "128", "-1", "frame_", 4, $true)
    $pExt = Start-Process -FilePath $ffmpegExe -ArgumentList $extractArgs -NoNewWindow -Wait -PassThru
    $extractedPngs = Get-ChildItem $vidFramesDir -Filter "frame_*.png"
    if ($pExt.ExitCode -ne 0 -or $extractedPngs.Count -lt 2) { throw "视频提取 PNG 失败" }
    Write-Host "[PASS] 视频提取 PNG 序列成功：共 $($extractedPngs.Count) 张 (示例: $($extractedPngs[0].Name))"

    # 4. PNG 序列合成 MP4
    $concatList = Join-Path $workDir "concat.txt"
    [DesktopToolbox.Views.FFmpegStudioWindow]::WriteConcatListFile($sorted, 6, $concatList) | Out-Null
    $outMp4 = Join-Path $workDir "merged.mp4"
    $pMp4 = Start-Process -FilePath $ffmpegExe -ArgumentList "-y -f concat -safe 0 -i `"$concatList`" -vf `"pad=ceil(iw/2)*2:ceil(ih/2)*2`" -fps_mode vfr -c:v libx264 -pix_fmt yuv420p -movflags +faststart `"$outMp4`"" -NoNewWindow -Wait -PassThru
    if ($pMp4.ExitCode -ne 0 -or (Get-Item $outMp4).Length -le 0) { throw "PNG 合成 MP4 失败" }
    Write-Host "[PASS] PNG 合成 MP4 成功 ($( (Get-Item $outMp4).Length ) bytes)"

    # 5. PNG 序列合成高质量透明 GIF (palettegen + paletteuse)
    $outGif = Join-Path $workDir "merged.gif"
    $pGif = Start-Process -FilePath $ffmpegExe -ArgumentList "-y -f concat -safe 0 -i `"$concatList`" -vf `"split[s0][s1];[s0]palettegen=reserve_transparent=1:stats_mode=diff[p];[s1][p]paletteuse=dither=floyd_steinberg:alpha_threshold=128`" -loop 0 `"$outGif`"" -NoNewWindow -Wait -PassThru
    if ($pGif.ExitCode -ne 0 -or (Get-Item $outGif).Length -le 0) { throw "PNG 合成 GIF 失败" }
    Write-Host "[PASS] PNG 合成高质量 GIF 成功 ($( (Get-Item $outGif).Length ) bytes)"

    # 6. GIF 拆分为透明 PNG + 真实每帧时序解析
    $gifTiming = [DesktopToolbox.Views.FFmpegStudioWindow]::AnalyzeGifTiming($outGif, $true)
    if ($gifTiming.Count -lt 3) { throw "GIF 帧解析数量不足: $($gifTiming.Count)" }
    $gifSplitDir = Join-Path $workDir "gif_split"
    New-Item -ItemType Directory -Force -Path $gifSplitDir | Out-Null
    $pSplit = Start-Process -FilePath $ffmpegExe -ArgumentList "-y -i `"$outGif`" -fps_mode passthrough -pix_fmt rgba `"$gifSplitDir\gif_%04d.png`"" -NoNewWindow -Wait -PassThru
    [DesktopToolbox.Views.FFmpegStudioWindow]::WriteGifTimingJson($gifSplitDir, "gif_", $gifTiming)
    $splitPngs = Get-ChildItem $gifSplitDir -Filter "gif_*.png"
    $timingJsonPath = Join-Path $gifSplitDir "frames_timing.json"
    if ($pSplit.ExitCode -ne 0 -or $splitPngs.Count -lt 3 -or -not (Test-Path $timingJsonPath)) { throw "GIF 拆分 PNG 或导出时序 JSON 失败" }
    Write-Host "[PASS] GIF 拆分为透明 PNG 与真实时序导出成功：共 $($splitPngs.Count) 帧（第 1 帧延迟 $($gifTiming[0].DelayMs) ms）"

    # 7. PNG 序列合成 APNG
    $outApng = Join-Path $workDir "merged.apng"
    $pApng = Start-Process -FilePath $ffmpegExe -ArgumentList "-y -f concat -safe 0 -i `"$concatList`" -vf `"format=rgba`" -f apng -plays 0 -pix_fmt rgba `"$outApng`"" -NoNewWindow -Wait -PassThru
    if ($pApng.ExitCode -ne 0 -or (Get-Item $outApng).Length -le 0) { throw "PNG 合成 APNG 失败" }
    Write-Host "[PASS] PNG 合成 APNG 成功 ($( (Get-Item $outApng).Length ) bytes)"

    # 8. Sprite Sheet + 帧坐标 JSON 导出
    $outSheet = Join-Path $workDir "sprite_sheet.png"
    $sheetSummary = ""
    $slices = [DesktopToolbox.Views.FFmpegStudioWindow]::ExportSpriteSheetWithJson($sorted, $outSheet, 2, 4, 96, 96, $true, $true, [ref]$sheetSummary)
    $sheetJson = [System.IO.Path]::ChangeExtension($outSheet, ".json")
    if (-not (Test-Path $outSheet) -or -not (Test-Path $sheetJson) -or $slices.Count -ne 4) { throw "Sprite Sheet 或 JSON 导出失败" }
    $sheetImg = [System.Drawing.Image]::FromFile($outSheet)
    $expectedW = 2 * 96 + 4 # 196
    $expectedH = 2 * 96 + 4 # 196
    $dimOk = ($sheetImg.Width -eq $expectedW -and $sheetImg.Height -eq $expectedH)
    $sheetImg.Dispose()
    if (-not $dimOk) { throw "Sprite Sheet 尺寸错误" }
    Write-Host "[PASS] Sprite Sheet 与帧坐标 JSON 导出成功 ($expectedW x $expectedH, 4 切片): $sheetSummary"

    Write-Host "ALL_FFMPEG_REAL_TESTS_PASSED"
}
finally {
    if (Test-Path $workDir) { Remove-Item -Path $workDir -Recurse -Force -ErrorAction SilentlyContinue }
}
