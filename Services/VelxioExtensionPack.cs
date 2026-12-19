using System;
using System.IO;
using System.Text;

namespace DesktopToolbox.Services
{
    /// <summary>
    /// Velxio 开源本地扩展注入包（遵循 AGPL v3，不依赖官网登录与会员服务）：
    /// 1. 后端扩展 (app/pro_local): 本地 .vlx 项目存储、自定义 OpenAI 兼容大模型网关、STM32/RPi 开源仿真桥、同端口 SPA 托管。
    /// 2. 前端扩展 (src/local_ext): ESP32-C6 开发板注册、本地项目保存/导入导出取代官网登录弹窗、AI 电路与固件助手悬浮窗。
    /// 3. E 盘全持久化 Docker Compose 配置生成器。
    /// </summary>
    public static class VelxioExtensionPack
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static void ApplyAll(string velxioRootDir, string srcDir, int port)
        {
            string projectsDir = Path.Combine(velxioRootDir, "projects");
            string bootImagesDir = Path.Combine(velxioRootDir, "boot-images");
            string toolsDir = Path.Combine(velxioRootDir, "tools");
            string dockerDataDir = Path.Combine(velxioRootDir, "docker-data");
            string logsDir = Path.Combine(velxioRootDir, "logs");

            EnsureDir(projectsDir);
            EnsureDir(bootImagesDir);
            EnsureDir(toolsDir);
            EnsureDir(dockerDataDir);
            EnsureDir(logsDir);

            WriteBackendExtensions(srcDir);
            PatchBackendMainPy(srcDir);

            WriteFrontendExtensions(srcDir);
            PatchFrontendMainTsx(srcDir);
            PatchFrontendProBoardGate(srcDir);
            PatchFrontendStm32PwmAndClock(srcDir);

            WriteDockerComposeFile(velxioRootDir, srcDir, port);
        }

        private static void EnsureDir(string dir)
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        }

        private static void WriteFileUtf8(string path, string content)
        {
            EnsureDir(Path.GetDirectoryName(path));
            File.WriteAllText(path, content, Utf8NoBom);
        }

        private static void WriteBackendExtensions(string srcDir)
        {
            string proLocalDir = Path.Combine(srcDir, "backend", "app", "pro_local");
            EnsureDir(proLocalDir);

            WriteFileUtf8(Path.Combine(proLocalDir, "__init__.py"), BuildProLocalInitPy());
            WriteFileUtf8(Path.Combine(proLocalDir, "routes.py"), BuildProLocalRoutesPy());
            WriteFileUtf8(Path.Combine(proLocalDir, "oss_sim_bridge.py"), BuildOssSimBridgePy());
        }

        private static void PatchBackendMainPy(string srcDir)
        {
            string mainPy = Path.Combine(srcDir, "backend", "app", "main.py");
            if (!File.Exists(mainPy)) return;
            string text = File.ReadAllText(mainPy, Encoding.UTF8);
            if (text.Contains("# [DesktopToolbox-LocalExt]")) return;

            string injection = "\r\n# [DesktopToolbox-LocalExt]\r\n" +
                               "try:\r\n" +
                               "    from app.pro_local import mount_local_extensions\r\n" +
                               "    mount_local_extensions(app)\r\n" +
                               "except Exception as _dt_ext_err:\r\n" +
                               "    logger.warning('DesktopToolbox local extension load skipped: %s', _dt_ext_err)\r\n";

            // 在文件末尾追加挂载调用，保证所有 /api/* 路由与钩子先完成注册
            File.WriteAllText(mainPy, text + injection, Utf8NoBom);
        }

        private static void WriteFrontendExtensions(string srcDir)
        {
            string extDir = Path.Combine(srcDir, "frontend", "src", "local_ext");
            EnsureDir(extDir);

            WriteFileUtf8(Path.Combine(extDir, "LocalAssistantWidget.tsx"), BuildFrontendWidgetTsx());
            WriteFileUtf8(Path.Combine(extDir, "index.tsx"), BuildFrontendIndexTsx());
        }

        private static void PatchFrontendMainTsx(string srcDir)
        {
            string mainTsx = Path.Combine(srcDir, "frontend", "src", "main.tsx");
            if (!File.Exists(mainTsx)) return;
            string text = File.ReadAllText(mainTsx, Encoding.UTF8);
            if (text.Contains("// [DesktopToolbox-LocalExt]")) return;

            string snippet = "\r\n// [DesktopToolbox-LocalExt]\r\n" +
                             "import { mountLocalExtensions } from './local_ext';\r\n" +
                             "mountLocalExtensions();\r\n";
            File.WriteAllText(mainTsx, text + snippet, Utf8NoBom);
        }

        private static void PatchFrontendProBoardGate(string srcDir)
        {
            // 允许在前端画布上直接放置并连接 ESP32-C6（通过 registerProBoards），并解除无意义官网登录提示词
            string boardTs = Path.Combine(srcDir, "frontend", "src", "types", "board.ts");
            if (!File.Exists(boardTs)) return;
            string text = File.ReadAllText(boardTs, Encoding.UTF8);
            if (!text.Contains("'esp32-c6'"))
            {
                text = text.Replace(
                    "| 'aitewinrobot-esp32c3-supermini'",
                    "| 'aitewinrobot-esp32c3-supermini'\n  | 'esp32-c6' // DesktopToolbox local open-source RISC-V registration");
                File.WriteAllText(boardTs, text, Utf8NoBom);
            }
        }

        private static void PatchFrontendStm32PwmAndClock(string srcDir)
        {
            string bridgeTs = Path.Combine(srcDir, "frontend", "src", "simulation", "Stm32Bridge.ts");
            if (File.Exists(bridgeTs))
            {
                string bt = File.ReadAllText(bridgeTs, Encoding.UTF8);
                if (!bt.Contains("onPwmChange:"))
                {
                    bt = bt.Replace(
                        "onPinDir: ((gpioPin: number, dir: 0 | 1) => void) | null = null;",
                        "onPinDir: ((gpioPin: number, dir: 0 | 1) => void) | null = null;\n  onPwmChange: ((gpioPin: number, duty: number, freqHz: number, timeMs?: number) => void) | null = null;");
                    bt = bt.Replace(
                        "private _pendingSensors: Array<Record<string, unknown>> = [];\n\n  constructor(boardId: string, boardKind: BoardKind) {\n    this.boardId = boardId;\n    this.boardKind = boardKind;\n  }",
                        "private _pendingSensors: Array<Record<string, unknown>> = [];\n  private _hasSimClock = false;\n  private _lastSimTimeMs = 0;\n  private _lastSimWallMs = 0;\n\n  constructor(boardId: string, boardKind: BoardKind) {\n    this.boardId = boardId;\n    this.boardKind = boardKind;\n  }\n\n  private _recordSimTime(simTimeMs: unknown): number {\n    if (typeof simTimeMs === 'number' && Number.isFinite(simTimeMs) && simTimeMs >= 0) {\n      this._hasSimClock = true;\n      if (simTimeMs >= this._lastSimTimeMs) {\n        this._lastSimTimeMs = simTimeMs;\n        this._lastSimWallMs = performance.now();\n      }\n      return simTimeMs;\n    }\n    return this.getSimTimeMs();\n  }\n\n  getSimTimeMs(): number {\n    if (!this._hasSimClock) return performance.now();\n    const idleWall = performance.now() - this._lastSimWallMs;\n    if (idleWall <= 65) return this._lastSimTimeMs;\n    return this._lastSimTimeMs + Math.min(250, idleWall - 65);\n  }\n\n  getGuestMicros(): number | null {\n    return this._hasSimClock ? this.getSimTimeMs() * 1000 : null;\n  }");
                    bt = bt.Replace(
                        "socket.onopen = () => {\n      this._connected = true;\n      this.onConnected?.();",
                        "socket.onopen = () => {\n      this._connected = true;\n      this._hasSimClock = false;\n      this._lastSimTimeMs = 0;\n      this._lastSimWallMs = performance.now();\n      this.onConnected?.();");
                    bt = bt.Replace(
                        "case 'gpio_change': {\n          const pin = msg.data.pin as number;\n          const state = (msg.data.state as number) === 1;\n          this.onPinChange?.(pin, state);\n          this.onPinChangeWithTime?.(pin, state, performance.now());\n          break;\n        }",
                        "case 'gpio_change': {\n          const pin = msg.data.pin as number;\n          const state = (msg.data.state as number) === 1;\n          const ts = this._recordSimTime(msg.data.sim_time_ms);\n          this.onPinChange?.(pin, state);\n          this.onPinChangeWithTime?.(pin, state, ts);\n          break;\n        }\n        case 'gpio_edges': {\n          const edges = msg.data.edges as Array<[number, number, number]> | undefined;\n          if (Array.isArray(edges)) {\n            for (let i = 0; i < edges.length; i++) {\n              const e = edges[i];\n              const pin = e[0];\n              const state = e[1] === 1;\n              const ts = this._recordSimTime(e[2]);\n              this.onPinChange?.(pin, state);\n              this.onPinChangeWithTime?.(pin, state, ts);\n            }\n          }\n          break;\n        }\n        case 'pwm_change': {\n          const pin = msg.data.pin as number;\n          const duty = Number(msg.data.duty ?? 0);\n          const freqHz = Number(msg.data.freq_hz ?? 0);\n          const ts = msg.data.sim_time_ms !== undefined ? this._recordSimTime(msg.data.sim_time_ms) : undefined;\n          this.onPwmChange?.(pin, duty, freqHz, ts);\n          break;\n        }\n        case 'sim_clock': {\n          this._recordSimTime(msg.data.sim_time_ms);\n          break;\n        }");
                    File.WriteAllText(bridgeTs, bt, Utf8NoBom);
                }
            }

            string storeTs = Path.Combine(srcDir, "frontend", "src", "store", "useSimulatorStore.ts");
            if (File.Exists(storeTs))
            {
                string st = File.ReadAllText(storeTs, Encoding.UTF8);
                if (!st.Contains("bridge.onPwmChange ="))
                {
                    st = st.Replace(
                        "private externalScope = new ExternalPinScopeFeed(() => performance.now());\n  private bridge: Stm32Bridge;\n  private _i2cTransactionListeners = new I2cEchoListeners();\n\n  /** The clock this board's scope samples are stamped on (see boardScopeClockMs). */\n  scopeClockMs(): number {\n    return performance.now();\n  }",
                        "private externalScope = new ExternalPinScopeFeed(() => this.scopeClockMs());\n  private bridge: Stm32Bridge;\n  private _i2cTransactionListeners = new I2cEchoListeners();\n\n  /** The clock this board's scope samples are stamped on (see boardScopeClockMs). */\n  scopeClockMs(): number {\n    return this.bridge.getSimTimeMs();\n  }\n\n  getGuestMicros(): number {\n    const us = this.bridge.getGuestMicros();\n    return us !== null ? us : performance.now() * 1000;\n  }");
                    st = st.Replace(
                        "bridge.onPinChangeWithTime = getOscilloscopeCallback(id);\n      // Record the guest's internal pull",
                        "bridge.onPinChangeWithTime = getOscilloscopeCallback(id);\n      bridge.onPinDir = (gpioPin, dir) => {\n        pinManagerMap.get(id)?.setPinDirection(gpioPin, dir);\n      };\n      bridge.onPwmChange = (gpioPin, duty, freqHz, timeMs) => {\n        const boardPm = pinManagerMap.get(id);\n        if (boardPm) {\n          if (freqHz > 0) boardPm.setPwmFreq(gpioPin, freqHz);\n          boardPm.updatePwm(gpioPin, duty, timeMs);\n        }\n      };\n      // Record the guest's internal pull");
                    File.WriteAllText(storeTs, st, Utf8NoBom);
                }
            }
        }

        public static void WriteDockerComposeFile(string velxioRootDir, string srcDir, int port)
        {
            string dockerData = Path.Combine(velxioRootDir, "docker-data").Replace("\\", "/");
            string projectsDir = Path.Combine(velxioRootDir, "projects").Replace("\\", "/");
            string bootImagesDir = Path.Combine(velxioRootDir, "boot-images").Replace("\\", "/");
            string srcFwd = srcDir.Replace("\\", "/");

            EnsureDir(Path.Combine(velxioRootDir, "docker-data", "data"));
            EnsureDir(Path.Combine(velxioRootDir, "docker-data", "arduino15"));
            EnsureDir(Path.Combine(velxioRootDir, "docker-data", "arduino-user"));
            EnsureDir(Path.Combine(velxioRootDir, "docker-data", "ccache"));
            EnsureDir(Path.Combine(velxioRootDir, "docker-data", "velxio-build"));

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# DesktopToolbox 自动生成的 Velxio Docker Compose 配置");
            sb.AppendLine("# 所有项目源码、数据、编译缓存与本地 .vlx 工程均绑定至 E 盘目录，避免占用 C 盘");
            sb.AppendLine("services:");
            sb.AppendLine("  velxio:");
            sb.AppendLine("    image: ghcr.io/davidmonterocrespo24/velxio:master");
            sb.AppendLine("    build:");
            sb.AppendLine("      context: " + srcFwd);
            sb.AppendLine("      dockerfile: Dockerfile.standalone");
            sb.AppendLine("    container_name: desktoptoolbox-velxio");
            sb.AppendLine("    restart: unless-stopped");
            sb.AppendLine("    ports:");
            sb.AppendLine("      - \"" + port + ":80\"");
            sb.AppendLine("    environment:");
            sb.AppendLine("      - DATABASE_URL=sqlite+aiosqlite:////app/data/velxio.db");
            sb.AppendLine("      - DATA_DIR=/app/data");
            sb.AppendLine("      - VELXIO_LOCAL_PROJECTS_DIR=/app/local-projects");
            sb.AppendLine("      - VELXIO_BOOT_IMAGES_DIR=/app/boot-images");
            sb.AppendLine("      - IDF_CCACHE_ENABLE=1");
            sb.AppendLine("      - CCACHE_DIR=/var/cache/ccache");
            sb.AppendLine("      - VELXIO_PERSISTENT_BUILD_DIR=1");
            sb.AppendLine("    volumes:");
            sb.AppendLine("      - " + dockerData + "/data:/app/data");
            sb.AppendLine("      - " + dockerData + "/arduino15:/root/.arduino15");
            sb.AppendLine("      - " + dockerData + "/arduino-user:/root/Arduino");
            sb.AppendLine("      - " + dockerData + "/ccache:/var/cache/ccache");
            sb.AppendLine("      - " + dockerData + "/velxio-build:/var/lib/velxio-build");
            sb.AppendLine("      - " + projectsDir + ":/app/local-projects");
            sb.AppendLine("      - " + bootImagesDir + ":/app/boot-images");
            sb.AppendLine("      - " + srcFwd + "/backend/app/pro_local:/app/backend/app/pro_local");

            WriteFileUtf8(Path.Combine(velxioRootDir, "docker-compose.desktoptoolbox.yml"), sb.ToString());
        }

        private static string BuildProLocalInitPy()
        {
            return @"from __future__ import annotations
import logging
import os
from pathlib import Path
from fastapi import FastAPI
from fastapi.responses import FileResponse, JSONResponse
from fastapi.staticfiles import StaticFiles

logger = logging.getLogger(__name__)

def _inject_local_toolchain_env() -> None:
    velxio_root = Path(__file__).resolve().parents[4]
    tools_raw = os.environ.get('VELXIO_TOOLS_DIR', '').strip()
    tools_dir = Path(tools_raw) if tools_raw else (velxio_root / 'tools')
    extra_dirs = [
        str(tools_dir / 'arduino-cli'),
        str(tools_dir / 'qemu'),
        str(tools_dir / 'renode'),
        str(tools_dir),
    ]
    existing_path = os.environ.get('PATH', '')
    parts = [d for d in extra_dirs if os.path.isdir(d) and d not in existing_path]
    if parts:
        os.environ['PATH'] = os.pathsep.join(parts) + os.pathsep + existing_path
    os.environ.setdefault('ARDUINO_DIRECTORIES_DATA', str(velxio_root / 'docker-data' / 'arduino15'))
    os.environ.setdefault('ARDUINO_DIRECTORIES_USER', str(velxio_root / 'docker-data' / 'arduino-user'))

def mount_local_extensions(app: FastAPI) -> None:
    _inject_local_toolchain_env()
    from app.pro_local.routes import router as local_ext_router
    from app.pro_local.oss_sim_bridge import register_oss_sim_bridges

    app.include_router(local_ext_router, prefix='/api/local-ext', tags=['local-ext'])
    register_oss_sim_bridges()

    # 若未在路由中提供 /health，则补充标准健康检查端点
    has_health = any(getattr(r, 'path', None) == '/health' for r in app.routes)
    if not has_health:
        @app.get('/health')
        async def _dt_health():
            return JSONResponse({'status': 'ok', 'source': 'desktoptoolbox-local-ext'})

    # 当通过 DesktopToolbox 原生模式托管时，同一端口直接提供 frontend/dist 静态网站与 SPA 回退
    dist_dir_raw = os.environ.get('VELXIO_SERVE_FRONTEND_DIST', '').strip()
    if dist_dir_raw and os.path.isdir(dist_dir_raw):
        dist_dir = Path(dist_dir_raw).resolve()
        index_html = dist_dir / 'index.html'
        if index_html.is_file():
            # 移除原生根目录 JSON 欢迎路由，让原生模式同端口可直接打开完整 React 前端页面
            app.router.routes[:] = [r for r in app.router.routes if getattr(r, 'path', None) != '/']
            assets_dir = dist_dir / 'assets'
            if assets_dir.is_dir():
                app.mount('/assets', StaticFiles(directory=str(assets_dir)), name='dt_assets')

            @app.get('/', include_in_schema=False)
            async def _spa_root():
                return FileResponse(str(index_html))

            @app.get('/{full_path:path}', include_in_schema=False)
            async def _spa_fallback(full_path: str):
                if full_path.startswith('api/') or full_path == 'api':
                    return JSONResponse({'detail': 'Not Found'}, status_code=404)
                candidate = (dist_dir / full_path).resolve()
                if full_path and candidate.is_file() and str(candidate).startswith(str(dist_dir)):
                    return FileResponse(str(candidate))
                return FileResponse(str(index_html))
            logger.info('Velxio frontend SPA mounted from %s', dist_dir)
";
        }

        private static string BuildProLocalRoutesPy()
        {
            return @"from __future__ import annotations
import json
import os
import re
import shutil
from datetime import datetime
from pathlib import Path
from typing import Any, Optional

import httpx
from fastapi import APIRouter, HTTPException, Request
from pydantic import BaseModel

router = APIRouter()

_SAFE_NAME_RE = re.compile(r'[^A-Za-z0-9_\-\.\u4e00-\u9fa5]')

def _projects_dir() -> Path:
    raw = os.environ.get('VELXIO_LOCAL_PROJECTS_DIR', '').strip()
    p = Path(raw) if raw else (Path(__file__).resolve().parents[4] / 'projects')
    p.mkdir(parents=True, exist_ok=True)
    return p

def _tools_dir() -> Path:
    raw = os.environ.get('VELXIO_TOOLS_DIR', '').strip()
    p = Path(raw) if raw else (Path(__file__).resolve().parents[4] / 'tools')
    p.mkdir(parents=True, exist_ok=True)
    return p

def _boot_images_dir() -> Path:
    raw = os.environ.get('VELXIO_BOOT_IMAGES_DIR', '').strip()
    p = Path(raw) if raw else (Path(__file__).resolve().parents[4] / 'boot-images')
    p.mkdir(parents=True, exist_ok=True)
    return p

def _find_binary(names: list[str]) -> Optional[str]:
    tdir = _tools_dir()
    for n in names:
        hit = shutil.which(n)
        if hit:
            return hit
        for sub in (tdir, tdir / 'qemu', tdir / 'renode', tdir / 'arduino-cli'):
            cand = sub / (n if n.endswith('.exe') else n + ('.exe' if os.name == 'nt' else ''))
            if cand.is_file():
                return str(cand)
            if sub.is_dir() and 'renode' in n.lower():
                for deep in sub.rglob('Renode.exe'):
                    return str(deep)
    return None

@router.get('/status')
async def get_local_status():
    arduino_cli = _find_binary(['arduino-cli'])
    qemu_arm = _find_binary(['qemu-system-arm'])
    qemu_aarch64 = _find_binary(['qemu-system-aarch64'])
    qemu_riscv32 = _find_binary(['qemu-system-riscv32'])
    renode_bin = _find_binary(['renode', 'Renode'])

    libqemu_arm = os.environ.get('QEMU_STM32_LIB', '').strip()
    if not (libqemu_arm and os.path.isfile(libqemu_arm)):
        ext = '.dll' if os.name == 'nt' else '.so'
        cand = Path(__file__).resolve().parents[1] / 'services' / f'libqemu-arm{ext}'
        libqemu_arm = str(cand) if cand.is_file() else ''

    boot_dir = _boot_images_dir()
    has_pi_images = any(boot_dir.glob('*.img')) or any(boot_dir.glob('*.ext4')) or any(boot_dir.glob('velxio-*'))

    llm_ready = bool(os.environ.get('VELXIO_LLM_BASE_URL', '').strip())
    return {
        'status': 'ok',
        'runtimeMode': os.environ.get('VELXIO_RUNTIME_MODE', 'windows-native'),
        'projectsDir': str(_projects_dir()),
        'bootImagesDir': str(boot_dir),
        'toolsDir': str(_tools_dir()),
        'toolchains': {
            'arduinoCli': arduino_cli or '',
            'qemuArm': qemu_arm or '',
            'qemuAarch64': qemu_aarch64 or '',
            'qemuRiscv32': qemu_riscv32 or '',
            'renode': renode_bin or '',
            'libqemuArm': libqemu_arm,
            'hasPiBootImages': has_pi_images,
        },
        'capabilities': {
            'avr8Browser': True,
            'rp2040Browser': True,
            'spiceBrowser': True,
            'localProjects': True,
            'customLlmConfigured': llm_ready,
            'stm32Simulation': 'libqemu-arm' if libqemu_arm else ('qemu-system-arm' if qemu_arm else ('renode' if renode_bin else 'missing_emulator')),
            'rpiLinuxSimulation': 'qemu-aarch64' if (qemu_aarch64 and has_pi_images) else 'missing_qemu_or_image',
            'esp32c6Registered': True,
            'esp32c6BackendReady': bool(qemu_riscv32 or os.environ.get('IDF5_PATH', '')),
        },
    }

class SaveProjectReq(BaseModel):
    name: str
    payload: dict[str, Any]

@router.get('/projects')
async def list_projects():
    pdir = _projects_dir()
    items = []
    for f in sorted(pdir.glob('*.vlx'), key=lambda x: x.stat().st_mtime, reverse=True):
        st = f.stat()
        board_summary = ''
        try:
            data = json.loads(f.read_text(encoding='utf-8'))
            boards = [b.get('boardKind', '') for b in data.get('boards', []) if isinstance(b, dict)]
            board_summary = ', '.join(boards)
        except Exception:
            pass
        items.append({
            'fileName': f.name,
            'name': f.stem,
            'sizeBytes': st.st_size,
            'modifiedAt': datetime.fromtimestamp(st.st_mtime).strftime('%Y-%m-%d %H:%M:%S'),
            'boards': board_summary,
        })
    return {'projects': items, 'directory': str(pdir)}

@router.post('/projects')
async def save_project(req: SaveProjectReq):
    clean = _SAFE_NAME_RE.sub('_', (req.name or '').strip()).strip('._')
    if not clean:
        clean = 'velxio_project_' + datetime.now().strftime('%Y%m%d_%H%M%S')
    if not clean.lower().endswith('.vlx'):
        filename = clean + '.vlx'
    else:
        filename = clean
    target = (_projects_dir() / filename).resolve()
    if target.parent != _projects_dir().resolve():
        raise HTTPException(status_code=400, detail='Invalid file name')
    payload = dict(req.payload)
    payload.setdefault('format', 'velxio-project')
    payload.setdefault('version', 1)
    payload['name'] = Path(filename).stem
    payload['savedAt'] = datetime.now().isoformat()
    target.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding='utf-8')
    return {'ok': True, 'fileName': filename, 'path': str(target)}

@router.get('/projects/{file_name}')
async def load_project(file_name: str):
    clean = Path(file_name).name
    target = (_projects_dir() / clean).resolve()
    if not target.is_file() or target.parent != _projects_dir().resolve():
        raise HTTPException(status_code=404, detail='Project not found')
    return json.loads(target.read_text(encoding='utf-8'))

@router.delete('/projects/{file_name}')
async def delete_project(file_name: str):
    clean = Path(file_name).name
    target = (_projects_dir() / clean).resolve()
    if not target.is_file() or target.parent != _projects_dir().resolve():
        raise HTTPException(status_code=404, detail='Project not found')
    target.unlink()
    return {'ok': True}

class AiChatReq(BaseModel):
    mode: str = 'code'
    prompt: str
    boardKind: str = ''
    currentCode: str = ''
    compileError: str = ''
    baseUrl: str = ''
    apiKey: str = ''
    model: str = ''

@router.get('/ai/defaults')
async def get_ai_defaults():
    base = os.environ.get('VELXIO_LLM_BASE_URL', '').strip()
    model = os.environ.get('VELXIO_LLM_MODEL', '').strip()
    has_key = bool(os.environ.get('VELXIO_LLM_API_KEY', '').strip())
    return {'baseUrl': base, 'model': model, 'hasServerKey': has_key}

@router.post('/ai/chat')
async def ai_chat(req: AiChatReq):
    base_url = (req.baseUrl or os.environ.get('VELXIO_LLM_BASE_URL', '')).strip().rstrip('/')
    api_key = (req.apiKey or os.environ.get('VELXIO_LLM_API_KEY', '')).strip()
    model = (req.model or os.environ.get('VELXIO_LLM_MODEL', '') or 'gpt-4o-mini').strip()

    if not base_url:
        raise HTTPException(status_code=400, detail='尚未配置自定义大模型 API Base URL（例如 https://api.openai.com/v1 或 Ollama http://127.0.0.1:11434/v1）。')

    endpoint = base_url if base_url.endswith('/chat/completions') else f'{base_url}/chat/completions'
    sys_prompt = (
        '你是 Velxio 嵌入式硬件与电路仿真助手。请使用简体中文精准回答。\n'
        '当涉及编程时，请给出完整可直接运行的代码并包裹在单一 ```cpp / ```python 代码块中，'
        '同时列出清晰准确的引脚连线清单（开发板引脚 -> 元件引脚）。'
    )
    board_label = req.boardKind or '未指定'
    user_parts = [f'目标开发板：{board_label}', f'任务模式：{req.mode}', f'用户需求：\n{req.prompt}']
    if req.currentCode.strip():
        user_parts.append(f'当前代码：\n```\n{req.currentCode[:4000]}\n```')
    if req.compileError.strip():
        user_parts.append(f'报错信息：\n{req.compileError[:2500]}')

    headers = {'Content-Type': 'application/json'}
    if api_key:
        headers['Authorization'] = f'Bearer {api_key}'

    payload = {
        'model': model,
        'temperature': 0.2,
        'messages': [
            {'role': 'system', 'content': sys_prompt},
            {'role': 'user', 'content': '\n\n'.join(user_parts)},
        ],
    }

    try:
        async with httpx.AsyncClient(timeout=45.0) as client:
            resp = await client.post(endpoint, headers=headers, json=payload)
            if resp.status_code >= 400:
                raise HTTPException(status_code=resp.status_code, detail=f'大模型接口返回 HTTP {resp.status_code}: {resp.text[:300]}')
            data = resp.json()
            reply = data.get('choices', [{}])[0].get('message', {}).get('content', '')
            code_match = re.search(r'```(?:cpp|c\+\+|ino|python|py|c)?\r?\n([\s\S]+?)```', reply)
            return {'ok': True, 'reply': reply, 'extractedCode': code_match.group(1).strip() if code_match else ''}
    except HTTPException:
        raise
    except Exception as exc:
        raise HTTPException(status_code=502, detail=f'请求自定义大模型失败：{exc}')
";
        }

        private static string BuildOssSimBridgePy()
        {
            return @"from __future__ import annotations
import asyncio
import base64
import logging
import os
import shutil
import tempfile
from pathlib import Path
from typing import Any, Callable, Awaitable

from app.core.hooks import register_ws_sim_disconnect, register_ws_sim_handler

logger = logging.getLogger(__name__)

_ACTIVE_PROCS: dict[str, asyncio.subprocess.Process] = {}


def _find_tool(name: str) -> str | None:
    found = shutil.which(name)
    if found:
        return found
    tools_dir = os.environ.get('VELXIO_TOOLS_DIR', '').strip()
    if tools_dir:
        for base in (Path(tools_dir), Path(tools_dir) / 'qemu', Path(tools_dir) / 'renode'):
            cand = base / (name + ('.exe' if os.name == 'nt' and not name.endswith('.exe') else ''))
            if cand.is_file():
                return str(cand)
            if base.is_dir() and 'renode' in name.lower():
                for deep in base.rglob('Renode.exe'):
                    return str(deep)
    return None


async def _kill_client(client_id: str) -> None:
    proc = _ACTIVE_PROCS.pop(client_id, None)
    if proc and proc.returncode is None:
        try:
            proc.terminate()
            await asyncio.wait_for(proc.wait(), timeout=2.0)
        except Exception:
            try:
                proc.kill()
            except Exception:
                pass


def _build_renode_hook_py(board: str, is_f103: bool) -> str:
    b_low = board.lower()
    if is_f103:
        default_sysclk = 72000000
        default_hse = 8000000
    elif 'f401' in b_low:
        default_sysclk = 84000000
        default_hse = 25000000
    elif 'f411' in b_low or 'blackpill' in b_low:
        default_sysclk = 96000000
        default_hse = 25000000
    else:
        default_sysclk = 168000000
        default_hse = 8000000

    return f'''# -*- coding: utf-8 -*-
import clr
import System
from System.Reflection import BindingFlags
from System.Diagnostics import Stopwatch
from System.Threading import Thread

IS_F103 = {str(is_f103)}
DEFAULT_SYSCLK = {default_sysclk}
DEFAULT_HSE = {default_hse}

KEEP_REFS = []
mach = self.Machine
sb = mach.SystemBus
flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
W_DWORD = Antmicro.Renode.Peripherals.Bus.SysbusAccessWidth.DoubleWord
W_WORD = Antmicro.Renode.Peripherals.Bus.SysbusAccessWidth.Word
ACC_WRITE = Antmicro.Renode.Peripherals.Bus.Access.Write

def _vt_ms():
    return mach.ElapsedVirtualTime.TimeElapsed.TotalMilliseconds

def _emit(line):
    System.Console.WriteLine(line)
    System.Console.Out.Flush()

# ── 1. 硬件时钟树 (RCC -> NVIC SysTick + APB1/APB2 Timers & CC Channels) ────
APB1_TIMS = [""timer2"", ""timer3"", ""timer4"", ""timer5"", ""timer6"", ""timer7"", ""timer12"", ""timer13"", ""timer14""]
APB2_TIMS = [""timer1"", ""timer8"", ""timer9"", ""timer10"", ""timer11""]

cur_clocks = {{
    ""hclk"": DEFAULT_SYSCLK,
    ""apb1_tim"": DEFAULT_SYSCLK // 2 if (not IS_F103 and DEFAULT_SYSCLK > 96000000) else DEFAULT_SYSCLK,
    ""apb2_tim"": DEFAULT_SYSCLK,
}}

def _set_timer_freq(tname, freq_hz):
    try:
        tmr = mach[""sysbus."" + tname]
    except Exception:
        return
    if tmr is None:
        return
    try:
        if int(tmr.Frequency) != int(freq_hz):
            tmr.Frequency = int(freq_hz)
        chs_field = tmr.GetType().GetField(""channels"", flags)
        if chs_field is not None:
            chs = chs_field.GetValue(tmr)
            if chs is not None:
                for ch in chs:
                    tf = ch.GetType().GetField(""Timer"", flags)
                    if tf is not None:
                        ct = tf.GetValue(ch)
                        if ct is not None and int(ct.Frequency) != int(freq_hz):
                            ct.Frequency = int(freq_hz)
    except Exception:
        pass

def _apply_clocks(hclk, apb1_tim, apb2_tim):
    cur_clocks[""hclk""] = int(hclk)
    cur_clocks[""apb1_tim""] = int(apb1_tim)
    cur_clocks[""apb2_tim""] = int(apb2_tim)
    try:
        nvic = mach[""sysbus.nvic""]
        if nvic is not None and int(nvic.Frequency) != int(hclk):
            nvic.Frequency = int(hclk)
    except Exception:
        pass
    for tn in APB1_TIMS:
        _set_timer_freq(tn, apb1_tim)
    for tn in APB2_TIMS:
        _set_timer_freq(tn, apb2_tim)

try:
    mach[""sysbus.cpu""].PerformanceInMips = 35
except Exception:
    pass
_apply_clocks(cur_clocks[""hclk""], cur_clocks[""apb1_tim""], cur_clocks[""apb2_tim""])

AHB_DIV_TABLE = [1, 1, 1, 1, 1, 1, 1, 1, 2, 4, 8, 16, 64, 128, 256, 512]
APB_DIV_TABLE = [1, 1, 1, 1, 2, 4, 8, 16]

def _on_rcc_write(cpu, addr, width, value):
    try:
        if IS_F103:
            cfgr = sb.ReadDoubleWord(0x40021004)
            sw = cfgr & 0x3
            if sw == 0:
                sysclk = 8000000
            elif sw == 1:
                sysclk = DEFAULT_HSE
            elif sw == 2:
                pllsrc = (cfgr >> 16) & 0x1
                pllxtpre = (cfgr >> 17) & 0x1
                pllmul = ((cfgr >> 18) & 0xF) + 2
                if pllmul > 16:
                    pllmul = 16
                fin = 4000000 if pllsrc == 0 else (DEFAULT_HSE // (2 if pllxtpre else 1))
                sysclk = fin * pllmul
            else:
                return
            hclk = sysclk // AHB_DIV_TABLE[(cfgr >> 4) & 0xF]
            d1 = APB_DIV_TABLE[(cfgr >> 8) & 0x7]
            d2 = APB_DIV_TABLE[(cfgr >> 11) & 0x7]
            apb1_t = (hclk // d1) * (1 if d1 == 1 else 2)
            apb2_t = (hclk // d2) * (1 if d2 == 1 else 2)
            _apply_clocks(hclk, apb1_t, apb2_t)
        else:
            cfgr = sb.ReadDoubleWord(0x40023808)
            sw = cfgr & 0x3
            if sw == 0:
                sysclk = 16000000
            elif sw == 1:
                sysclk = DEFAULT_HSE
            elif sw == 2:
                pllcfgr = sb.ReadDoubleWord(0x40023804)
                pllm = pllcfgr & 0x3F
                plln = (pllcfgr >> 6) & 0x1FF
                pllp = (((pllcfgr >> 16) & 0x3) + 1) * 2
                pllsrc = (pllcfgr >> 22) & 0x1
                if pllm < 2 or plln < 2:
                    return
                if pllsrc == 0:
                    fin = 16000000
                else:
                    fin = DEFAULT_HSE
                    vco_in = fin // pllm
                    if vco_in < 900000 or vco_in > 2100000:
                        for cand_hse in (25000000, 8000000, 16000000, 12000000):
                            if 950000 <= (cand_hse // pllm) <= 2050000:
                                fin = cand_hse
                                break
                sysclk = (fin * plln) // (pllm * pllp)
            else:
                return
            hclk = sysclk // AHB_DIV_TABLE[(cfgr >> 4) & 0xF]
            d1 = APB_DIV_TABLE[(cfgr >> 10) & 0x7]
            d2 = APB_DIV_TABLE[(cfgr >> 13) & 0x7]
            apb1_t = (hclk // d1) * (1 if d1 == 1 else 2)
            apb2_t = (hclk // d2) * (1 if d2 == 1 else 2)
            _apply_clocks(hclk, apb1_t, apb2_t)
    except Exception:
        pass

KEEP_REFS.append(_on_rcc_write)
if IS_F103:
    sb.AddWatchpointHook(0x40021004, W_DWORD, ACC_WRITE, _on_rcc_write)
else:
    sb.AddWatchpointHook(0x40023804, W_DWORD, ACC_WRITE, _on_rcc_write)
    sb.AddWatchpointHook(0x40023808, W_DWORD, ACC_WRITE, _on_rcc_write)

# ── 2. 全引脚物理输出连接监听 (覆盖硬件 TIM AF 复用 PWM 与普通 ODR/BSRR) ──────
PORT_NAMES = [""gpioPortA"", ""gpioPortB"", ""gpioPortC"", ""gpioPortD"", ""gpioPortE""]
edge_window_start = {{}}
edge_window_count = {{}}

def _attach_pin_hook(linear_pin, conn):
    def _on_state(state):
        vt = _vt_ms()
        st = 1 if state else 0
        ws = edge_window_start.get(linear_pin, -100.0)
        wc = edge_window_count.get(linear_pin, 0)
        if vt - ws >= 20.0:
            edge_window_start[linear_pin] = vt
            wc = 0
        wc += 1
        edge_window_count[linear_pin] = wc
        # 20ms 窗口内允许最多 160 个边沿（4kHz 完整无损，更高频保留窗口前 80 个周期供示波器高倍观察）
        if wc <= 160:
            _emit(""@@EDGE:{{0}}:{{1}}:{{2:.4f}}"".format(linear_pin, st, vt))
    act = System.Action[bool](_on_state)
    KEEP_REFS.append(act)
    conn.AddStateChangedHook(act)

for p_idx, p_name in enumerate(PORT_NAMES):
    try:
        gp = mach[""sysbus."" + p_name]
        if gp is not None:
            for pin in range(16):
                try:
                    conn = gp.Connections[pin]
                    if conn is not None:
                        _attach_pin_hook(p_idx * 16 + pin, conn)
                except Exception:
                    pass
    except Exception:
        pass

# ── 3. 硬件 GPIO 方向/上下拉 & 硬件 TIM 寄存器级 PWM 占空比/频率状态提取 ──────
# (port_idx, pin, af_num) -> (tim_base, ch_idx, is_apb2, is_32bit, is_adv)
F4_AF_TIM_MAP = {{
    # AF1: TIM1, TIM2
    (0, 8, 1):  (0x40010000, 0, True,  False, True),
    (0, 9, 1):  (0x40010000, 1, True,  False, True),
    (0, 10, 1): (0x40010000, 2, True,  False, True),
    (0, 11, 1): (0x40010000, 3, True,  False, True),
    (4, 9, 1):  (0x40010000, 0, True,  False, True),
    (4, 11, 1): (0x40010000, 1, True,  False, True),
    (4, 13, 1): (0x40010000, 2, True,  False, True),
    (4, 14, 1): (0x40010000, 3, True,  False, True),
    (0, 0, 1):  (0x40000000, 0, False, True,  False),
    (0, 5, 1):  (0x40000000, 0, False, True,  False),
    (0, 15, 1): (0x40000000, 0, False, True,  False),
    (0, 1, 1):  (0x40000000, 1, False, True,  False),
    (1, 3, 1):  (0x40000000, 1, False, True,  False),
    (0, 2, 1):  (0x40000000, 2, False, True,  False),
    (1, 10, 1): (0x40000000, 2, False, True,  False),
    (0, 3, 1):  (0x40000000, 3, False, True,  False),
    (1, 11, 1): (0x40000000, 3, False, True,  False),
    # AF2: TIM3, TIM4, TIM5
    (0, 6, 2):  (0x40000400, 0, False, False, False),
    (1, 4, 2):  (0x40000400, 0, False, False, False),
    (2, 6, 2):  (0x40000400, 0, False, False, False),
    (0, 7, 2):  (0x40000400, 1, False, False, False),
    (1, 5, 2):  (0x40000400, 1, False, False, False),
    (2, 7, 2):  (0x40000400, 1, False, False, False),
    (1, 0, 2):  (0x40000400, 2, False, False, False),
    (2, 8, 2):  (0x40000400, 2, False, False, False),
    (1, 1, 2):  (0x40000400, 3, False, False, False),
    (2, 9, 2):  (0x40000400, 3, False, False, False),
    (1, 6, 2):  (0x40000800, 0, False, False, False),
    (3, 12, 2): (0x40000800, 0, False, False, False),
    (1, 7, 2):  (0x40000800, 1, False, False, False),
    (3, 13, 2): (0x40000800, 1, False, False, False),
    (1, 8, 2):  (0x40000800, 2, False, False, False),
    (3, 14, 2): (0x40000800, 2, False, False, False),
    (1, 9, 2):  (0x40000800, 3, False, False, False),
    (3, 15, 2): (0x40000800, 3, False, False, False),
    (0, 0, 2):  (0x40000C00, 0, False, True,  False),
    (0, 1, 2):  (0x40000C00, 1, False, True,  False),
    (0, 2, 2):  (0x40000C00, 2, False, True,  False),
    (0, 3, 2):  (0x40000C00, 3, False, True,  False),
    # AF3: TIM8, TIM9, TIM10, TIM11
    (2, 6, 3):  (0x40010400, 0, True,  False, True),
    (2, 7, 3):  (0x40010400, 1, True,  False, True),
    (2, 8, 3):  (0x40010400, 2, True,  False, True),
    (2, 9, 3):  (0x40010400, 3, True,  False, True),
    (0, 2, 3):  (0x40014000, 0, True,  False, False),
    (4, 5, 3):  (0x40014000, 0, True,  False, False),
    (0, 3, 3):  (0x40014000, 1, True,  False, False),
    (4, 6, 3):  (0x40014000, 1, True,  False, False),
    (1, 8, 3):  (0x40014400, 0, True,  False, False),
    (1, 9, 3):  (0x40014800, 0, True,  False, False),
    # AF9: TIM12, TIM13, TIM14
    (1, 14, 9): (0x40001800, 0, False, False, False),
    (1, 15, 9): (0x40001800, 1, False, False, False),
    (0, 6, 9):  (0x40001C00, 0, False, False, False),
    (0, 7, 9):  (0x40002000, 0, False, False, False),
}}

# F103 默认定时器引脚映射 (port_idx, pin) -> (tim_base, ch_idx, is_apb2, is_32bit, is_adv)
F1_PIN_TIM_MAP = {{
    (0, 8):  (0x40012C00, 0, True,  False, True),
    (0, 9):  (0x40012C00, 1, True,  False, True),
    (0, 10): (0x40012C00, 2, True,  False, True),
    (0, 11): (0x40012C00, 3, True,  False, True),
    (0, 0):  (0x40000000, 0, False, False, False),
    (0, 1):  (0x40000000, 1, False, False, False),
    (0, 2):  (0x40000000, 2, False, False, False),
    (0, 3):  (0x40000000, 3, False, False, False),
    (0, 6):  (0x40000400, 0, False, False, False),
    (0, 7):  (0x40000400, 1, False, False, False),
    (1, 0):  (0x40000400, 2, False, False, False),
    (1, 1):  (0x40000400, 3, False, False, False),
    (1, 6):  (0x40000800, 0, False, False, False),
    (1, 7):  (0x40000800, 1, False, False, False),
    (1, 8):  (0x40000800, 2, False, False, False),
    (1, 9):  (0x40000800, 3, False, False, False),
}}

last_dir = {{}}
last_pull = {{}}
last_pwm = {{}}
af_pins = set()

def _eval_tim_channel(tim_base, ch_idx, is_apb2, is_32bit, is_adv):
    cr1 = sb.ReadDoubleWord(tim_base + 0x00)
    if (cr1 & 0x1) == 0:
        return (0.0, 0.0)
    if is_adv:
        bdtr = sb.ReadDoubleWord(tim_base + 0x44)
        if ((bdtr >> 15) & 0x1) == 0:
            return (0.0, 0.0)
    ccer = sb.ReadDoubleWord(tim_base + 0x20)
    ccxe = (ccer >> (ch_idx * 4)) & 0x1
    if ccxe == 0:
        return (0.0, 0.0)
    ccxp = (ccer >> (ch_idx * 4 + 1)) & 0x1
    ccmr_off = 0x18 if ch_idx < 2 else 0x1C
    ccmr = sb.ReadDoubleWord(tim_base + ccmr_off)
    shift = (ch_idx & 1) * 8
    ccs = (ccmr >> shift) & 0x3
    ocm = (ccmr >> (shift + 4)) & 0x7
    if ccs != 0 or ocm not in (6, 7):
        return (0.0, 0.0)
    mask = 0xFFFFFFFF if is_32bit else 0xFFFF
    psc = sb.ReadDoubleWord(tim_base + 0x28) & 0xFFFF
    arr = sb.ReadDoubleWord(tim_base + 0x2C) & mask
    ccr = sb.ReadDoubleWord(tim_base + 0x34 + ch_idx * 4) & mask
    period = arr + 1
    if period <= 0:
        return (0.0, 0.0)
    tclk = cur_clocks[""apb2_tim""] if is_apb2 else cur_clocks[""apb1_tim""]
    freq_hz = float(tclk) / float((psc + 1) * period)
    ratio = 1.0 if ccr >= period else (float(ccr) / float(period))
    duty = ratio if ocm == 6 else (1.0 - ratio)
    if ccxp == 1:
        duty = 1.0 - duty
    # 0% 或 100% 恒定占空比交由直流引脚状态驱动，仅对 0<duty<1 激活模拟平滑 PWM
    if duty <= 0.0001 or duty >= 0.9999:
        return (0.0, round(freq_hz, 2))
    return (round(duty, 5), round(freq_hz, 2))

def _refresh_pwm_all():
    vt = _vt_ms()
    active_now = {{}}
    for (p_idx, pin) in list(af_pins):
        linear = p_idx * 16 + pin
        info = None
        if IS_F103:
            info = F1_PIN_TIM_MAP.get((p_idx, pin))
        else:
            gbase = 0x40020000 + p_idx * 0x400
            afr_off = 0x20 if pin < 8 else 0x24
            afr = sb.ReadDoubleWord(gbase + afr_off)
            af_num = (afr >> ((pin & 7) * 4)) & 0xF
            info = F4_AF_TIM_MAP.get((p_idx, pin, af_num))
        if info is not None:
            duty, freq = _eval_tim_channel(*info)
            if duty > 0.0:
                active_now[linear] = (duty, freq)
    for linear, prev_val in list(last_pwm.items()):
        if linear not in active_now and prev_val[0] > 0.0:
            last_pwm[linear] = (0.0, 0.0)
            _emit(""@@PWM:{{0}}:0:0:{{1:.4f}}"".format(linear, vt))
    for linear, cur_val in active_now.items():
        if last_pwm.get(linear) != cur_val:
            last_pwm[linear] = cur_val
            _emit(""@@PWM:{{0}}:{{1:.5f}}:{{2:.2f}}:{{3:.4f}}"".format(linear, cur_val[0], cur_val[1], vt))

def _poll_gpio_and_pwm():
    try:
        for p_idx in range(5 if not IS_F103 else 4):
            gbase = (0x40010800 + p_idx * 0x400) if IS_F103 else (0x40020000 + p_idx * 0x400)
            if IS_F103:
                crl = sb.ReadDoubleWord(gbase + 0x00)
                crh = sb.ReadDoubleWord(gbase + 0x04)
                odr = sb.ReadDoubleWord(gbase + 0x0C)
                for pin in range(16):
                    cfg4 = ((crl >> (pin * 4)) & 0xF) if pin < 8 else ((crh >> ((pin - 8) * 4)) & 0xF)
                    mode = cfg4 & 0x3
                    cnf = (cfg4 >> 2) & 0x3
                    linear = p_idx * 16 + pin
                    d = 1 if mode > 0 else 0
                    if last_dir.get(linear) != d:
                        last_dir[linear] = d
                        _emit(""@@DIR:{{0}}:{{1}}"".format(linear, d))
                    if mode == 0 and cnf == 2:
                        pull = 1 if ((odr >> pin) & 1) else 2
                    else:
                        pull = 0
                    if last_pull.get(linear, 0) != pull:
                        last_pull[linear] = pull
                        _emit(""@@PULL:{{0}}:{{1}}"".format(linear, pull))
                    if mode > 0 and cnf >= 2:
                        af_pins.add((p_idx, pin))
                    else:
                        af_pins.discard((p_idx, pin))
            else:
                moder = sb.ReadDoubleWord(gbase + 0x00)
                pupdr = sb.ReadDoubleWord(gbase + 0x0C)
                for pin in range(16):
                    m = (moder >> (pin * 2)) & 0x3
                    p = (pupdr >> (pin * 2)) & 0x3
                    linear = p_idx * 16 + pin
                    d = 1 if m in (1, 2) else 0
                    if last_dir.get(linear) != d:
                        last_dir[linear] = d
                        _emit(""@@DIR:{{0}}:{{1}}"".format(linear, d))
                    pull = p if p in (1, 2) else 0
                    if last_pull.get(linear, 0) != pull:
                        last_pull[linear] = pull
                        _emit(""@@PULL:{{0}}:{{1}}"".format(linear, pull))
                    if m == 2:
                        af_pins.add((p_idx, pin))
                    else:
                        af_pins.discard((p_idx, pin))
        _refresh_pwm_all()
    except Exception:
        pass

# ── 4. USART 串口输出监听 (usart1/2/3 CharReceived) ──────────────────────────
for u_idx, u_name in [(0, ""usart1""), (1, ""usart2""), (2, ""usart3"")]:
    try:
        u = mach[""sysbus."" + u_name]
        if u is not None:
            def _make_u(idx):
                def _on_ch(b):
                    _emit(""@@UART:{{0}}:{{1}}"".format(idx, int(b)))
                KEEP_REFS.append(_on_ch)
                return _on_ch
            u.CharReceived += _make_u(u_idx)
    except Exception as ue:
        _emit(""@@WARN:UART:"" + str(ue))

# ── 5. 1:1 实时物理时钟同步器 (Real-Time Pacer & 40ms 示波器同步心跳) ────────
wall_sw = Stopwatch()
pacer_tick = [0]
pacer_base_vt = [0.0]
pacer_started = [False]

def _on_pacer():
    vt = _vt_ms()
    if not pacer_started[0]:
        pacer_started[0] = True
        pacer_base_vt[0] = vt
        wall_sw.Restart()
        return
    sim_delta = vt - pacer_base_vt[0]
    wall_delta = wall_sw.Elapsed.TotalMilliseconds
    ahead = sim_delta - wall_delta
    if ahead > 8.0:
        sleep_ms = int(min(50.0, ahead))
        if sleep_ms > 0:
            Thread.Sleep(sleep_ms)
    elif ahead < -250.0:
        # 若偶发宿主机卡顿落后过多，重对齐基线避免追赶冲刺导致波形压缩
        pacer_base_vt[0] = vt
        wall_sw.Restart()
    pacer_tick[0] += 1
    if (pacer_tick[0] & 1) == 0:
        _poll_gpio_and_pwm()
    if (pacer_tick[0] & 3) == 0:
        _emit(""@@SYNC:{{0:.4f}}"".format(vt))

try:
    pacer = Antmicro.Renode.Peripherals.Timers.LimitTimer(
        mach.ClockSource, 10000, None, ""velxio_rt_pacer"", 100,
        Antmicro.Renode.Time.Direction.Ascending, True,
        Antmicro.Renode.Time.WorkMode.Periodic,
        eventEnabled=True, autoUpdate=True
    )
    pacer_act = System.Action(_on_pacer)
    KEEP_REFS.append(pacer)
    KEEP_REFS.append(pacer_act)
    pacer.LimitReached += pacer_act
except Exception as pe:
    _emit(""@@WARN:PACER:"" + str(pe))

_emit(""@@RENODE_READY"")
'''


async def _stream_renode(proc: asyncio.subprocess.Process, client_id: str, callback: Callable[[str, dict], Awaitable[None]]) -> None:
    announced_dir: dict[int, int] = {}

    async def _pump_stdout():
        assert proc.stdout is not None
        while True:
            line = await proc.stdout.readline()
            if not line:
                break
            # 批量读取当前管道中已就绪的行，合并连续边沿以降低高帧率下的 WS 开销
            batch_lines = [line]
            while True:
                # StreamReader 内部缓冲区若有完整换行则立即取出合并处理
                buf = getattr(proc.stdout, '_buffer', None)
                if buf and b'\n' in buf and len(batch_lines) < 64:
                    nxt = await proc.stdout.readline()
                    if nxt:
                        batch_lines.append(nxt)
                        continue
                break

            edge_batch: list[list[float | int]] = []

            async def _flush_edges():
                if not edge_batch:
                    return
                if len(edge_batch) == 1:
                    e = edge_batch[0]
                    await callback('gpio_change', {'pin': e[0], 'state': e[1], 'sim_time_ms': e[2]})
                else:
                    await callback('gpio_edges', {'edges': list(edge_batch)})
                edge_batch.clear()

            for raw in batch_lines:
                txt = raw.decode('utf-8', errors='replace').strip()
                if not txt:
                    continue
                if txt.startswith('@@EDGE:'):
                    parts = txt.split(':')
                    if len(parts) == 4:
                        try:
                            pin = int(parts[1])
                            st = int(parts[2])
                            vt_ms = float(parts[3])
                            if announced_dir.get(pin) != 1:
                                announced_dir[pin] = 1
                                await _flush_edges()
                                await callback('gpio_dir', {'pin': pin, 'dir': 1})
                            edge_batch.append([pin, st, vt_ms])
                        except Exception:
                            pass
                    continue

                await _flush_edges()

                if txt.startswith('@@DIR:'):
                    parts = txt.split(':')
                    if len(parts) == 3:
                        try:
                            pin = int(parts[1])
                            d = int(parts[2])
                            if announced_dir.get(pin) != d:
                                announced_dir[pin] = d
                                await callback('gpio_dir', {'pin': pin, 'dir': d})
                        except Exception:
                            pass
                    continue

                if txt.startswith('@@PULL:'):
                    parts = txt.split(':')
                    if len(parts) == 3:
                        try:
                            await callback('gpio_pull', {'pin': int(parts[1]), 'pull': int(parts[2])})
                        except Exception:
                            pass
                    continue

                if txt.startswith('@@PWM:'):
                    parts = txt.split(':')
                    if len(parts) == 5:
                        try:
                            await callback('pwm_change', {
                                'pin': int(parts[1]),
                                'duty': float(parts[2]),
                                'freq_hz': float(parts[3]),
                                'sim_time_ms': float(parts[4]),
                            })
                        except Exception:
                            pass
                    continue

                if txt.startswith('@@SYNC:'):
                    try:
                        await callback('sim_clock', {'sim_time_ms': float(txt.split(':')[1])})
                    except Exception:
                        pass
                    continue

                if txt.startswith('@@UART:'):
                    parts = txt.split(':')
                    if len(parts) == 3:
                        try:
                            uart_idx = int(parts[1])
                            ch = chr(int(parts[2]) & 0xFF)
                            await callback('serial_output', {'data': ch, 'uart': uart_idx})
                        except Exception:
                            pass
                    continue

                if txt == '@@RENODE_READY':
                    await callback('serial_output', {'data': '[Velxio Renode] STM32 开源仿真引擎已启动（硬件 TIM PWM / GPIO / 串口实时同步已就绪）\r\n', 'uart': 0})
                    continue

                if '[ERROR]' in txt or 'There was an error' in txt or 'Bad parameters' in txt or txt.startswith('@@WARN:'):
                    await callback('serial_output', {'data': txt + '\r\n', 'uart': 0})

            await _flush_edges()

    async def _pump_stderr():
        assert proc.stderr is not None
        while True:
            line = await proc.stderr.readline()
            if not line:
                break
            txt = line.decode('utf-8', errors='replace').strip()
            if txt and ('ERROR' in txt.upper() or 'EXCEPTION' in txt.upper()):
                await callback('serial_output', {'data': txt + '\r\n', 'uart': 0})

    try:
        await asyncio.gather(_pump_stdout(), _pump_stderr())
        rc = await proc.wait()
        await callback('system', {'event': 'exited', 'code': rc})
    except Exception as exc:
        logger.debug('[%s] renode stream end: %s', client_id, exc)
    finally:
        _ACTIVE_PROCS.pop(client_id, None)


async def _stream_process(proc: asyncio.subprocess.Process, client_id: str, callback: Callable[[str, dict], Awaitable[None]]) -> None:
    async def _pump(stream, is_err: bool):
        while True:
            line = await stream.readline()
            if not line:
                break
            txt = line.decode('utf-8', errors='replace')
            await callback('serial_output', {'data': txt, 'uart': 0})

    try:
        await asyncio.gather(
            _pump(proc.stdout, False) if proc.stdout else asyncio.sleep(0),
            _pump(proc.stderr, True) if proc.stderr else asyncio.sleep(0),
        )
        rc = await proc.wait()
        await callback('system', {'event': 'exited', 'code': rc})
    except Exception as exc:
        logger.debug('[%s] oss_sim_bridge stream end: %s', client_id, exc)
    finally:
        _ACTIVE_PROCS.pop(client_id, None)


async def _handle_ws_sim(websocket: object, client_id: str, msg_type: str, msg_data: dict, callback: Callable[[str, dict], Awaitable[None]]) -> bool:
    if msg_type in ('stop_stm32', 'stop_pi'):
        await _kill_client(client_id)
        await callback('system', {'event': 'stopped'})
        return True

    if msg_type == 'start_stm32':
        await _kill_client(client_id)
        firmware_b64 = msg_data.get('firmware_b64') or msg_data.get('firmware') or ''
        board = str(msg_data.get('board', 'stm32-bluepill'))
        machine = 'stm32vldiscovery' if 'bluepill' in board else 'netduinoplus2'
        qemu_arm = _find_tool('qemu-system-arm')
        renode = _find_tool('renode')

        if not qemu_arm and not renode:
            tools_dir = os.environ.get('VELXIO_TOOLS_DIR', 'E:\\APP\\DesktopToolboxTools\\velxio\\tools')
            await callback('error', {
                'message': f'当前主机未安装开源 STM32 仿真引擎（qemu-system-arm / renode / libqemu-arm）。如需运行 {board}，请安装开源 Renode 或 QEMU ARM 并将可执行文件放入 {tools_dir}\\renode 或 {tools_dir}\\qemu。'
            })
            return True

        # 优先使用 Renode（支持硬件定时器 TIM PWM / AF 复用 / GPIO / USART 实时同步）
        if renode:
            if not firmware_b64:
                await callback('error', {'message': '请先编译生成 STM32 固件后再启动 Renode。'})
                return True
            tmp_dir = Path(tempfile.mkdtemp(prefix='velxio_renode_'))
            fw_bytes = base64.b64decode(firmware_b64)
            is_elf = fw_bytes.startswith(b'\x7fELF')
            is_f103 = 'bluepill' in board.lower() or 'f103' in board.lower()
            fw_path = tmp_dir / ('firmware.elf' if is_elf else 'firmware.bin')
            fw_path.write_bytes(fw_bytes)
            hook_path = tmp_dir / 'gpio_hook.py'
            hook_path.write_text(_build_renode_hook_py(board, is_f103), encoding='utf-8')
            repl = 'platforms/cpus/stm32f103.repl' if is_f103 else 'platforms/cpus/stm32f4.repl'
            fw_fwd = str(fw_path).replace('\\', '/')
            hook_fwd = str(hook_path).replace('\\', '/')
            if is_elf:
                load_block = f'sysbus LoadELF @{fw_fwd}\n'
            else:
                load_block = f'sysbus LoadBinary @{fw_fwd} 0x08000000\ncpu VectorTableOffset 0x08000000\n'
            resc_path = tmp_dir / 'run.resc'
            resc_path.write_text(
                f'mach create\n'
                f'machine LoadPlatformDescription @{repl}\n'
                f'{load_block}'
                f'include @{hook_fwd}\n'
                f'start\n',
                encoding='utf-8',
            )
            proc = await asyncio.create_subprocess_exec(
                renode, '--disable-gui', '--plain', '--console', str(resc_path),
                stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
            )
            _ACTIVE_PROCS[client_id] = proc
            await callback('system', {'event': 'booted', 'engine': f'renode ({repl})'})
            asyncio.create_task(_stream_renode(proc, client_id, callback))
            return True

        if qemu_arm:
            if not firmware_b64:
                await callback('error', {'message': '请先编译生成 STM32 ELF/BIN 固件后再启动 QEMU。'})
                return True
            tmp_dir = Path(tempfile.mkdtemp(prefix='velxio_stm32_'))
            fw_path = tmp_dir / 'firmware.elf'
            fw_path.write_bytes(base64.b64decode(firmware_b64))
            proc = await asyncio.create_subprocess_exec(
                qemu_arm, '-M', machine, '-nographic', '-semihosting-config', 'enable=on,target=native', '-kernel', str(fw_path),
                stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
            )
            _ACTIVE_PROCS[client_id] = proc
            await callback('system', {'event': 'booted', 'engine': f'qemu-system-arm ({machine})'})
            asyncio.create_task(_stream_process(proc, client_id, callback))
            return True

    if msg_type == 'stm32_gpio_in':
        proc = _ACTIVE_PROCS.get(client_id)
        if proc and proc.stdin:
            try:
                linear = int(msg_data.get('pin', -1))
                st = bool(msg_data.get('state', 0))
                if 0 <= linear < 80:
                    port_letter = 'ABCDE'[linear // 16]
                    pin_num = linear % 16
                    cmd = f'sysbus.gpioPort{port_letter} OnGPIO {pin_num} {str(st)}\n'
                    proc.stdin.write(cmd.encode('utf-8'))
                    await proc.stdin.drain()
            except Exception:
                pass
            return True

    if msg_type == 'start_pi':
        await _kill_client(client_id)
        board = str(msg_data.get('board', 'raspberry-pi-3'))
        qemu_sys = _find_tool('qemu-system-arm') if ('zero' in board or '-1' in board or '-2' in board) else _find_tool('qemu-system-aarch64')
        boot_dir = Path(os.environ.get('VELXIO_BOOT_IMAGES_DIR', 'E:\\APP\\DesktopToolboxTools\\velxio\\boot-images'))
        kernels = list(boot_dir.glob('*kernel*'))
        rootfs_list = list(boot_dir.glob('*.ext4')) + list(boot_dir.glob('*.img'))

        if not qemu_sys or not kernels or not rootfs_list:
            await callback('error', {
                'message': f'Raspberry Pi Linux 本地开源仿真需准备：\n1. qemu-system-aarch64 / qemu-system-arm\n2. 将开源 ARM Linux 内核 (*kernel*) 与 rootfs (*.ext4/*.img) 放入 {boot_dir}'
            })
            return True

        proc = await asyncio.create_subprocess_exec(
            qemu_sys, '-M', 'virt', '-cpu', 'cortex-a53', '-m', '512M', '-nographic',
            '-kernel', str(kernels[0]), '-drive', f'file={rootfs_list[0]},format=raw,if=virtio',
            '-append', 'root=/dev/vda rw console=ttyAMA0',
            stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
        )
        _ACTIVE_PROCS[client_id] = proc
        await callback('system', {'event': 'booted', 'engine': f'qemu-linux ({board})'})
        asyncio.create_task(_stream_process(proc, client_id, callback))
        return True

    if msg_type in ('stm32_serial_input', 'serial_input'):
        proc = _ACTIVE_PROCS.get(client_id)
        if proc and proc.stdin:
            text = str(msg_data.get('data', ''))
            uart_idx = int(msg_data.get('uart', 0) or 0)
            u_name = {0: 'usart1', 1: 'usart2', 2: 'usart3'}.get(uart_idx, 'usart1')
            cmds = ''.join(f'sysbus.{u_name} WriteChar {b}\n' for b in text.encode('utf-8'))
            if cmds:
                proc.stdin.write(cmds.encode('utf-8'))
                await proc.stdin.drain()
            return True
    return False


async def _handle_ws_disconnect(client_id: str) -> None:
    await _kill_client(client_id)


def register_oss_sim_bridges() -> None:
    register_ws_sim_handler(_handle_ws_sim)
    register_ws_sim_disconnect(_handle_ws_disconnect)
";
        }

        private static string BuildFrontendIndexTsx()
        {
            return @"import React from 'react';
import { createRoot } from 'react-dom/client';
import { registerProBoards, markProBoardsSettled } from '../lib/proBoardRegistry';
import { installSaveActionImpl } from '../lib/proSaveAction';
import { buildVlxPayload } from '../utils/vlxFile';
import { LocalAssistantWidget, openLocalProjectsDrawer } from './LocalAssistantWidget';

export function mountLocalExtensions(): void {
  try {
    // 1. 注册本地开源 ESP32-C6 DevKitM-1 开发板（免会员限制，保留后端真实工具链状态提示）
    registerProBoards([
      {
        kind: 'esp32-c6',
        label: 'ESP32-C6 DevKitM-1',
        fqbn: 'esp32:esp32:esp32c6',
        description: 'RISC-V Wi-Fi 6 / BLE 5 / Zigbee (本地开源扩展注册)',
        tag: 'velxio-esp32-c3',
        size: { w: 205, h: 102 },
        supportsMicroPython: true,
        supportsEspIdf: true,
        espidfFqbn: 'esp32:esp32:esp32c6',
        esp32Family: 'esp32-c6',
      },
    ]);
    markProBoardsSettled();
  } catch (err) {
    console.warn('[local_ext] registerProBoards failed:', err);
  }

  // 2. 将 Save 按钮接入本地磁盘 .vlx 保存与项目管理器（无需登录官网）
  installSaveActionImpl(() => {
    openLocalProjectsDrawer(buildVlxPayload());
  });

  // 3. 挂载中文 AI 助手与本地项目库悬浮面板
  if (!document.getElementById('dt-velxio-local-ext-root')) {
    const host = document.createElement('div');
    host.id = 'dt-velxio-local-ext-root';
    document.body.appendChild(host);
    createRoot(host).render(<LocalAssistantWidget />);
  }
}
";
        }

        private static string BuildFrontendWidgetTsx()
        {
            return @"import React, { useEffect, useState } from 'react';
import { useEditorStore } from '../store/useEditorStore';
import { useSimulatorStore } from '../store/useSimulatorStore';
import { useProjectStore } from '../store/useProjectStore';
import { triggerDownloadVlx, buildVlxPayload, type VlxPayload } from '../utils/vlxFile';

type OpenDrawerFn = (snapshot?: VlxPayload) => void;
let _openProjectsCb: OpenDrawerFn | null = null;

export function openLocalProjectsDrawer(snapshot?: VlxPayload): void {
  if (_openProjectsCb) _openProjectsCb(snapshot);
}

interface LocalProjectMeta {
  fileName: string;
  name: string;
  sizeBytes: number;
  modifiedAt: string;
  boards: string;
}

export const LocalAssistantWidget: React.FC = () => {
  const [open, setOpen] = useState(false);
  const [tab, setTab] = useState<'ai' | 'projects' | 'status'>('ai');

  // AI 状态
  const [baseUrl, setBaseUrl] = useState(() => localStorage.getItem('velxio_llm_url') || '');
  const [apiKey, setApiKey] = useState(() => sessionStorage.getItem('velxio_llm_key') || '');
  const [model, setModel] = useState(() => localStorage.getItem('velxio_llm_model') || 'gpt-4o-mini');
  const [aiMode, setAiMode] = useState<'circuit' | 'code' | 'debug'>('code');
  const [prompt, setPrompt] = useState('');
  const [aiReply, setAiReply] = useState('');
  const [extractedCode, setExtractedCode] = useState('');
  const [aiBusy, setAiBusy] = useState(false);

  // 本地项目状态
  const [projects, setProjects] = useState<LocalProjectMeta[]>([]);
  const [projName, setProjName] = useState('my_circuit');
  const [projMsg, setProjMsg] = useState('');

  // 本机真实状态
  const [sysStatus, setSysStatus] = useState<any>(null);

  const refreshProjects = async () => {
    try {
      const r = await fetch('/api/local-ext/projects');
      if (r.ok) {
        const j = await r.json();
        setProjects(j.projects || []);
      }
    } catch {}
  };

  const refreshStatus = async () => {
    try {
      const r = await fetch('/api/local-ext/status');
      if (r.ok) setSysStatus(await r.json());
    } catch {}
  };

  useEffect(() => {
    _openProjectsCb = () => {
      setOpen(true);
      setTab('projects');
      const cur = useProjectStore.getState().currentProject;
      if (cur?.slug || cur?.id) setProjName(cur.slug || cur.id || 'my_circuit');
      refreshProjects();
    };
    fetch('/api/local-ext/ai/defaults').then(r => r.ok ? r.json() : null).then(d => {
      if (d) {
        if (!localStorage.getItem('velxio_llm_url') && d.baseUrl) setBaseUrl(d.baseUrl);
        if (!localStorage.getItem('velxio_llm_model') && d.model) setModel(d.model);
      }
    }).catch(() => {});
    refreshStatus();
    return () => { _openProjectsCb = null; };
  }, []);

  const runAi = async () => {
    if (!prompt.trim()) return;
    localStorage.setItem('velxio_llm_url', baseUrl);
    localStorage.setItem('velxio_llm_model', model);
    if (apiKey) sessionStorage.setItem('velxio_llm_key', apiKey);
    setAiBusy(true);
    setAiReply('');
    setExtractedCode('');
    try {
      const sim = useSimulatorStore.getState();
      const ed = useEditorStore.getState();
      const activeBoard = sim.boards.find(b => b.id === sim.activeBoardId) || sim.boards[0];
      const activeFile = ed.files.find(f => f.id === ed.activeFileId) || ed.files[0];
      const resp = await fetch('/api/local-ext/ai/chat', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          mode: aiMode,
          prompt,
          boardKind: activeBoard?.boardKind || '',
          currentCode: activeFile?.content || '',
          baseUrl,
          apiKey,
          model,
        }),
      });
      const data = await resp.json();
      if (!resp.ok) {
        setAiReply('请求失败：' + (data.detail || resp.statusText));
      } else {
        setAiReply(data.reply || '');
        setExtractedCode(data.extractedCode || '');
      }
    } catch (e: any) {
      setAiReply('请求异常：' + (e?.message || e));
    } finally {
      setAiBusy(false);
    }
  };

  const applyCodeToEditor = () => {
    if (!extractedCode) return;
    const ed = useEditorStore.getState();
    const activeFile = ed.files.find(f => f.id === ed.activeFileId) || ed.files[0];
    if (activeFile) {
      ed.setFileContent(activeFile.id, extractedCode);
      setProjMsg('已将 AI 生成的代码写入 ' + activeFile.name);
    } else {
      ed.setCode(extractedCode);
      setProjMsg('已将 AI 生成的代码写入编辑器');
    }
  };

  const saveLocalProject = async () => {
    try {
      const payload = buildVlxPayload({ name: projName });
      const r = await fetch('/api/local-ext/projects', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name: projName, payload }),
      });
      const d = await r.json();
      if (!r.ok) throw new Error(d.detail || '保存失败');
      setProjMsg('已保存至本地 E 盘项目库：' + d.fileName);
      refreshProjects();
    } catch (e: any) {
      setProjMsg('保存失败：' + (e?.message || e));
    }
  };

  const loadLocalProject = async (fileName: string) => {
    try {
      const r = await fetch('/api/local-ext/projects/' + encodeURIComponent(fileName));
      if (!r.ok) throw new Error('读取失败');
      const data = await r.json();
      useSimulatorStore.getState().loadProjectState(data as any);
      setProjMsg('已加载项目：' + fileName);
    } catch (e: any) {
      setProjMsg('加载失败：' + (e?.message || e));
    }
  };

  if (!open) {
    return (
      <button
        onClick={() => { setOpen(true); refreshProjects(); refreshStatus(); }}
        style={{
          position: 'fixed', right: 18, bottom: 18, zIndex: 9999,
          background: '#0ea5e9', color: '#fff', border: 'none', borderRadius: 999,
          padding: '10px 16px', fontWeight: 700, cursor: 'pointer',
          boxShadow: '0 4px 16px rgba(14,165,233,0.4)', fontSize: 13,
        }}
      >
        本地扩展 · AI 与项目库
      </button>
    );
  }

  return (
    <div style={{
      position: 'fixed', right: 16, bottom: 16, width: 410, maxHeight: '78vh', zIndex: 9999,
      background: '#161b26', color: '#f1f5f9', border: '1px solid #334155',
      borderRadius: 12, boxShadow: '0 10px 30px rgba(0,0,0,0.5)',
      display: 'flex', flexDirection: 'column', fontSize: 12.5, overflow: 'hidden',
    }}>
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', padding: '10px 14px', background: '#1e2536', borderBottom: '1px solid #334155' }}>
        <strong>Velxio 本地开源扩展中心</strong>
        <button onClick={() => setOpen(false)} style={{ background: 'transparent', color: '#94a3b8', border: 'none', cursor: 'pointer', fontSize: 15 }}>✕</button>
      </div>

      <div style={{ display: 'flex', gap: 6, padding: '8px 12px', background: '#131722', borderBottom: '1px solid #262c3b' }}>
        {(['ai', 'projects', 'status'] as const).map(k => (
          <button key={k} onClick={() => { setTab(k); if (k === 'projects') refreshProjects(); if (k === 'status') refreshStatus(); }}
            style={{
              flex: 1, padding: '6px 8px', borderRadius: 6, border: 'none', cursor: 'pointer', fontWeight: 600,
              background: tab === k ? '#0ea5e9' : '#252b3b', color: tab === k ? '#fff' : '#cbd5e1',
            }}>
            {k === 'ai' ? 'AI 电路/代码助手' : k === 'projects' ? '本地 .vlx 项目' : '本机引擎状态'}
          </button>
        ))}
      </div>

      <div style={{ padding: 12, overflowY: 'auto', flex: 1 }}>
        {tab === 'ai' && (
          <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
            <input placeholder='LLM Base URL (如 https://api.openai.com/v1)' value={baseUrl} onChange={e => setBaseUrl(e.target.value)}
              style={{ padding: 7, borderRadius: 6, background: '#0f131d', color: '#f1f5f9', border: '1px solid #334155' }} />
            <div style={{ display: 'flex', gap: 6 }}>
              <input placeholder='模型名 (如 gpt-4o-mini)' value={model} onChange={e => setModel(e.target.value)}
                style={{ flex: 1, padding: 7, borderRadius: 6, background: '#0f131d', color: '#f1f5f9', border: '1px solid #334155' }} />
              <input type='password' placeholder='API Key (可用服务端已配)' value={apiKey} onChange={e => setApiKey(e.target.value)}
                style={{ flex: 1, padding: 7, borderRadius: 6, background: '#0f131d', color: '#f1f5f9', border: '1px solid #334155' }} />
            </div>
            <select value={aiMode} onChange={e => setAiMode(e.target.value as any)}
              style={{ padding: 7, borderRadius: 6, background: '#0f131d', color: '#f1f5f9', border: '1px solid #334155' }}>
              <option value='code'>模式：编写/修改当前开发板代码</option>
              <option value='circuit'>模式：AI 生成电路方案与连线清单</option>
              <option value='debug'>模式：排查报错并给出修复代码</option>
            </select>
            <textarea rows={3} placeholder='输入需求（如：用 Arduino 控制 LED 每 500ms 闪烁一次）...' value={prompt} onChange={e => setPrompt(e.target.value)}
              style={{ padding: 8, borderRadius: 6, background: '#0f131d', color: '#f1f5f9', border: '1px solid #334155', resize: 'vertical' }} />
            <div style={{ display: 'flex', gap: 8 }}>
              <button disabled={aiBusy} onClick={runAi}
                style={{ flex: 1, padding: '8px 10px', borderRadius: 6, background: '#0ea5e9', color: '#fff', border: 'none', fontWeight: 600, cursor: 'pointer' }}>
                {aiBusy ? '正在请求大模型...' : '发送给 AI 助手'}
              </button>
              {extractedCode && (
                <button onClick={applyCodeToEditor}
                  style={{ padding: '8px 10px', borderRadius: 6, background: '#10b981', color: '#fff', border: 'none', fontWeight: 600, cursor: 'pointer' }}>
                  写入编辑器
                </button>
              )}
            </div>
            {aiReply && (
              <pre style={{ whiteSpace: 'pre-wrap', background: '#0f131d', padding: 8, borderRadius: 6, border: '1px solid #262c3b', maxHeight: 220, overflowY: 'auto', margin: 0 }}>{aiReply}</pre>
            )}
          </div>
        )}

        {tab === 'projects' && (
          <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
            <div style={{ display: 'flex', gap: 6 }}>
              <input value={projName} onChange={e => setProjName(e.target.value)} placeholder='项目名称'
                style={{ flex: 1, padding: 7, borderRadius: 6, background: '#0f131d', color: '#f1f5f9', border: '1px solid #334155' }} />
              <button onClick={saveLocalProject}
                style={{ padding: '7px 12px', borderRadius: 6, background: '#10b981', color: '#fff', border: 'none', fontWeight: 600, cursor: 'pointer' }}>
                保存到本地 E 盘
              </button>
              <button onClick={() => triggerDownloadVlx({ name: projName })}
                style={{ padding: '7px 10px', borderRadius: 6, background: '#334155', color: '#fff', border: 'none', cursor: 'pointer' }}>
                导出 .vlx
              </button>
            </div>
            {projMsg && <div style={{ color: '#38bdf8' }}>{projMsg}</div>}
            <div style={{ display: 'flex', flexDirection: 'column', gap: 6, maxHeight: 250, overflowY: 'auto' }}>
              {projects.length === 0 ? <div style={{ color: '#94a3b8' }}>本地项目库暂无已保存的 .vlx 工程。</div> : projects.map(p => (
                <div key={p.fileName} style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', padding: 8, background: '#0f131d', borderRadius: 6, border: '1px solid #262c3b' }}>
                  <div>
                    <div style={{ fontWeight: 600 }}>{p.fileName}</div>
                    <div style={{ fontSize: 11, color: '#94a3b8' }}>{p.boards || '无主板'} · {p.modifiedAt}</div>
                  </div>
                  <button onClick={() => loadLocalProject(p.fileName)}
                    style={{ padding: '5px 10px', borderRadius: 5, background: '#2563eb', color: '#fff', border: 'none', cursor: 'pointer' }}>
                    打开
                  </button>
                </div>
              ))}
            </div>
          </div>
        )}

        {tab === 'status' && (
          <pre style={{ whiteSpace: 'pre-wrap', background: '#0f131d', padding: 8, borderRadius: 6, border: '1px solid #262c3b', margin: 0 }}>
            {sysStatus ? JSON.stringify(sysStatus, null, 2) : '正在读取本机真实工具链与仿真状态...'}
          </pre>
        )}
      </div>
    </div>
  );
};
";
        }
    }
}
