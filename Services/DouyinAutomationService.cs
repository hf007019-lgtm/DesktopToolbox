using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopToolbox.Services
{
    public class DouyinCollectedVideo : INotifyPropertyChanged
    {
        private bool _isSelected = true;
        private string _statusText = "待下载";
        private string _savedFilePath = string.Empty;

        public string VideoId { get; set; }
        public string Title { get; set; }
        public string Author { get; set; }
        public long LikeCount { get; set; }
        public string VideoUrl { get; set; }
        public bool IsDuplicate { get; set; }

        public bool IsSelected
        {
            get { return _isSelected; }
            set { _isSelected = value; OnPropertyChanged("IsSelected"); }
        }

        public string StatusText
        {
            get { return _statusText; }
            set { _statusText = value; OnPropertyChanged("StatusText"); }
        }

        public string SavedFilePath
        {
            get { return _savedFilePath; }
            set
            {
                _savedFilePath = value ?? string.Empty;
                OnPropertyChanged("SavedFilePath");
                OnPropertyChanged("HasSavedFile");
            }
        }

        public bool HasSavedFile
        {
            get { return !string.IsNullOrWhiteSpace(_savedFilePath) && File.Exists(_savedFilePath); }
        }

        public string LikeCountText
        {
            get
            {
                if (LikeCount <= 0) return "-";
                if (LikeCount >= 10000) return string.Format("{0:0.0}万", LikeCount / 10000.0);
                return LikeCount.ToString();
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string name)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }
    }

    public class DouyinHistoryRecord
    {
        public string VideoId { get; set; }
        public string Title { get; set; }
        public string FilePath { get; set; }
        public string DownloadedAt { get; set; }
    }

    /// <summary>
    /// E 盘持久化抖音下载去重历史记录
    /// </summary>
    public class DouyinHistoryStore
    {
        private readonly string _historyPath;
        private readonly Dictionary<string, DouyinHistoryRecord> _map = new Dictionary<string, DouyinHistoryRecord>(StringComparer.OrdinalIgnoreCase);
        private readonly object _sync = new object();

        public DouyinHistoryStore(string baseDir)
        {
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                baseDir = @"E:\APP\DesktopToolboxTools\yt-dlp";
            }
            try
            {
                if (!Directory.Exists(baseDir)) Directory.CreateDirectory(baseDir);
            }
            catch
            {
            }
            _historyPath = Path.Combine(baseDir, "douyin_downloaded_history.json");
            Load();
        }

        public int Count
        {
            get { lock (_sync) { return _map.Count; } }
        }

        public bool Contains(string videoId)
        {
            if (string.IsNullOrWhiteSpace(videoId)) return false;
            lock (_sync)
            {
                return _map.ContainsKey(videoId.Trim());
            }
        }

        public void MarkDownloaded(string videoId, string title, string filePath)
        {
            if (string.IsNullOrWhiteSpace(videoId)) return;
            lock (_sync)
            {
                _map[videoId.Trim()] = new DouyinHistoryRecord
                {
                    VideoId = videoId.Trim(),
                    Title = title ?? string.Empty,
                    FilePath = filePath ?? string.Empty,
                    DownloadedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                };
                SaveLocked();
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _map.Clear();
                SaveLocked();
            }
        }

        private void Load()
        {
            lock (_sync)
            {
                _map.Clear();
                try
                {
                    if (!File.Exists(_historyPath)) return;
                    string json = File.ReadAllText(_historyPath, Encoding.UTF8);
                    List<DouyinHistoryRecord> list = JsonHelper.Deserialize<List<DouyinHistoryRecord>>(json);
                    if (list != null)
                    {
                        for (int i = 0; i < list.Count; i++)
                        {
                            if (list[i] != null && !string.IsNullOrWhiteSpace(list[i].VideoId))
                            {
                                _map[list[i].VideoId.Trim()] = list[i];
                            }
                        }
                    }
                }
                catch
                {
                }
            }
        }

        private void SaveLocked()
        {
            try
            {
                List<DouyinHistoryRecord> list = new List<DouyinHistoryRecord>(_map.Values);
                string json = JsonHelper.Serialize(list, true);
                File.WriteAllText(_historyPath, json, Encoding.UTF8);
            }
            catch
            {
            }
        }
    }

    public class DouyinSearchOptions
    {
        public string Keyword { get; set; }
        public int TargetCount { get; set; }
        public string IncludeKeywords { get; set; }
        public string ExcludeKeywords { get; set; }
        public bool SkipDuplicates { get; set; }
        public string ProfileDirectory { get; set; }
    }

    public class DouyinSearchResult
    {
        public bool Success { get; set; }
        public bool Cancelled { get; set; }
        public string ErrorMessage { get; set; }
        public List<DouyinCollectedVideo> Videos { get; set; }
        public int SkippedDuplicateCount { get; set; }
        public int FilteredOutCount { get; set; }

        public DouyinSearchResult()
        {
            Videos = new List<DouyinCollectedVideo>();
        }
    }

    /// <summary>
    /// 基于本机可见浏览器（Edge / Chrome）+ 原生 CDP 协议的抖音关键词视频自动采集器
    /// 遇登录或滑块验证时等待用户在可见窗口手动完成后自动继续，不尝试绕过验证码。
    /// </summary>
    public static class DouyinSearchCollector
    {
        private static readonly Regex VideoIdRegex = new Regex(@"(?:/video/|modal_id=)(\d{15,22})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string FindBrowserExecutable()
        {
            string[] candidates = new string[]
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(candidates[i]) && File.Exists(candidates[i]))
                {
                    return candidates[i];
                }
            }
            return string.Empty;
        }

        private static int FindFreePort(int startPort)
        {
            for (int port = startPort; port < startPort + 80; port++)
            {
                TcpListener listener = null;
                try
                {
                    listener = new TcpListener(IPAddress.Loopback, port);
                    listener.Start();
                    return port;
                }
                catch
                {
                }
                finally
                {
                    if (listener != null)
                    {
                        try { listener.Stop(); } catch { }
                    }
                }
            }
            return startPort;
        }

        private static List<string> SplitTerms(string raw)
        {
            List<string> list = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            string[] parts = raw.Split(new char[] { ',', '，', ';', '；', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string t = parts[i].Trim();
                if (!string.IsNullOrWhiteSpace(t)) list.Add(t);
            }
            return list;
        }

        private static bool MatchesFilters(string title, string author, List<string> includes, List<string> excludes)
        {
            string hay = ((title ?? string.Empty) + " " + (author ?? string.Empty)).ToLowerInvariant();
            for (int i = 0; i < excludes.Count; i++)
            {
                if (hay.Contains(excludes[i].ToLowerInvariant())) return false;
            }
            if (includes.Count > 0)
            {
                bool matchedAny = false;
                for (int i = 0; i < includes.Count; i++)
                {
                    if (hay.Contains(includes[i].ToLowerInvariant()))
                    {
                        matchedAny = true;
                        break;
                    }
                }
                if (!matchedAny) return false;
            }
            return true;
        }

        public static DouyinSearchResult Collect(
            DouyinSearchOptions options,
            DouyinHistoryStore history,
            Action<string> onStatus,
            Action<DouyinCollectedVideo> onVideoDiscovered,
            CancellationToken cancelToken)
        {
            DouyinSearchResult result = new DouyinSearchResult();
            string browserExe = FindBrowserExecutable();
            if (string.IsNullOrWhiteSpace(browserExe))
            {
                result.ErrorMessage = "未检测到本机安装的 Edge 或 Chrome 浏览器，无法执行自动采集。";
                return result;
            }

            string keyword = (options.Keyword ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(keyword))
            {
                result.ErrorMessage = "请先输入要搜索的关键词。";
                return result;
            }

            int targetCount = Math.Max(1, Math.Min(100, options.TargetCount <= 0 ? 10 : options.TargetCount));
            List<string> includeTerms = SplitTerms(options.IncludeKeywords);
            List<string> excludeTerms = SplitTerms(options.ExcludeKeywords);

            string profileDir = string.IsNullOrWhiteSpace(options.ProfileDirectory)
                ? @"E:\APP\DesktopToolboxTools\yt-dlp\douyin_browser_profile"
                : options.ProfileDirectory;
            try
            {
                if (!Directory.Exists(profileDir)) Directory.CreateDirectory(profileDir);
            }
            catch (Exception ex)
            {
                result.ErrorMessage = "无法创建浏览器独立配置目录：" + ex.Message;
                return result;
            }

            int port = FindFreePort(9233);
            string searchUrl = "https://www.douyin.com/search/" + Uri.EscapeDataString(keyword) + "?type=video";

            Process browserProc = null;
            try
            {
                if (onStatus != null) onStatus("正在启动专用浏览器窗口（登录态保存在 E 盘）...");

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = browserExe;
                psi.Arguments = string.Format(
                    "--remote-debugging-port={0} --user-data-dir=\"{1}\" --no-first-run --no-default-browser-check --window-size=1280,860 \"{2}\"",
                    port, profileDir, searchUrl);
                psi.UseShellExecute = false;
                browserProc = Process.Start(psi);

                string wsUrl = WaitForPageWebSocketUrl(port, cancelToken);
                if (cancelToken.IsCancellationRequested)
                {
                    result.Cancelled = true;
                    return result;
                }
                if (string.IsNullOrWhiteSpace(wsUrl))
                {
                    result.ErrorMessage = "未能连接到专用浏览器调试接口，请关闭可能冲突的残留专用浏览器窗口后重试。";
                    return result;
                }

                RunCdpCollectionAsync(wsUrl, keyword, targetCount, includeTerms, excludeTerms, options.SkipDuplicates, history, result, onStatus, onVideoDiscovered, cancelToken).GetAwaiter().GetResult();
                result.Success = !result.Cancelled && string.IsNullOrWhiteSpace(result.ErrorMessage);
                return result;
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                return result;
            }
            catch (Exception ex)
            {
                if (cancelToken.IsCancellationRequested)
                {
                    result.Cancelled = true;
                }
                else
                {
                    result.ErrorMessage = "浏览器采集异常：" + ex.Message;
                }
                return result;
            }
            finally
            {
                if (browserProc != null)
                {
                    try
                    {
                        if (!browserProc.HasExited)
                        {
                            browserProc.CloseMainWindow();
                            if (!browserProc.WaitForExit(1500))
                            {
                                browserProc.Kill();
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static string WaitForPageWebSocketUrl(int port, CancellationToken ct)
        {
            string endpoint = string.Format("http://127.0.0.1:{0}/json/list", port);
            for (int i = 0; i < 35; i++)
            {
                if (ct.IsCancellationRequested) return string.Empty;
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(endpoint);
                    req.Proxy = null;
                    req.Timeout = 1500;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        List<Dictionary<string, object>> pages = JsonHelper.Deserialize<List<Dictionary<string, object>>>(json);
                        if (pages != null)
                        {
                            string fallback = string.Empty;
                            for (int p = 0; p < pages.Count; p++)
                            {
                                Dictionary<string, object> item = pages[p];
                                string type = item.ContainsKey("type") ? Convert.ToString(item["type"]) : string.Empty;
                                string url = item.ContainsKey("url") ? Convert.ToString(item["url"]) : string.Empty;
                                string ws = item.ContainsKey("webSocketDebuggerUrl") ? Convert.ToString(item["webSocketDebuggerUrl"]) : string.Empty;
                                if (!string.Equals(type, "page", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(ws)) continue;
                                if (url.IndexOf("douyin.com", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    return ws;
                                }
                                if (string.IsNullOrWhiteSpace(fallback)) fallback = ws;
                            }
                            if (!string.IsNullOrWhiteSpace(fallback)) return fallback;
                        }
                    }
                }
                catch
                {
                }
                Thread.Sleep(400);
            }
            return string.Empty;
        }

        private static async Task RunCdpCollectionAsync(
            string wsUrl,
            string keyword,
            int targetCount,
            List<string> includeTerms,
            List<string> excludeTerms,
            bool skipDuplicates,
            DouyinHistoryStore history,
            DouyinSearchResult result,
            Action<string> onStatus,
            Action<DouyinCollectedVideo> onVideoDiscovered,
            CancellationToken ct)
        {
            using (ClientWebSocket ws = new ClientWebSocket())
            {
                await ws.ConnectAsync(new Uri(wsUrl), ct);

                int msgId = 1;
                Dictionary<int, TaskCompletionSource<Dictionary<string, object>>> pending = new Dictionary<int, TaskCompletionSource<Dictionary<string, object>>>();
                Queue<string> searchRequestIds = new Queue<string>();
                object lockObj = new object();
                HashSet<string> seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                Action<string, string, string, long> tryAcceptVideo = delegate(string vid, string title, string author, long likes)
                {
                    if (string.IsNullOrWhiteSpace(vid)) return;
                    vid = vid.Trim();
                    lock (lockObj)
                    {
                        if (seenIds.Contains(vid)) return;
                        seenIds.Add(vid);
                    }

                    if (!MatchesFilters(title, author, includeTerms, excludeTerms))
                    {
                        result.FilteredOutCount++;
                        return;
                    }

                    bool isDup = history != null && history.Contains(vid);
                    if (isDup && skipDuplicates)
                    {
                        result.SkippedDuplicateCount++;
                        return;
                    }

                    if (result.Videos.Count >= targetCount) return;

                    DouyinCollectedVideo item = new DouyinCollectedVideo
                    {
                        VideoId = vid,
                        Title = string.IsNullOrWhiteSpace(title) ? ("抖音视频_" + vid) : title.Trim(),
                        Author = string.IsNullOrWhiteSpace(author) ? "-" : author.Trim(),
                        LikeCount = likes,
                        VideoUrl = "https://www.douyin.com/video/" + vid,
                        IsDuplicate = isDup,
                        IsSelected = !isDup,
                        StatusText = isDup ? "历史已下载" : "待下载"
                    };
                    result.Videos.Add(item);
                    if (onVideoDiscovered != null) onVideoDiscovered(item);
                };

                // 后台读取 CDP 消息循环
                Task readLoop = Task.Run(async delegate
                {
                    byte[] buf = new byte[65536];
                    StringBuilder msgBuf = new StringBuilder();
                    while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                    {
                        try
                        {
                            WebSocketReceiveResult r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
                            if (r.MessageType == WebSocketMessageType.Close) break;
                            msgBuf.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
                            if (!r.EndOfMessage) continue;

                            string raw = msgBuf.ToString();
                            msgBuf.Clear();

                            Dictionary<string, object> obj = JsonHelper.Deserialize<Dictionary<string, object>>(raw);
                            if (obj == null) continue;

                            if (obj.ContainsKey("id"))
                            {
                                int rid = Convert.ToInt32(obj["id"]);
                                TaskCompletionSource<Dictionary<string, object>> tcs = null;
                                lock (lockObj)
                                {
                                    if (pending.ContainsKey(rid))
                                    {
                                        tcs = pending[rid];
                                        pending.Remove(rid);
                                    }
                                }
                                if (tcs != null) tcs.TrySetResult(obj);
                            }
                            else if (obj.ContainsKey("method"))
                            {
                                string method = Convert.ToString(obj["method"]);
                                if (string.Equals(method, "Network.responseReceived", StringComparison.Ordinal))
                                {
                                    Dictionary<string, object> p = obj.ContainsKey("params") ? obj["params"] as Dictionary<string, object> : null;
                                    Dictionary<string, object> resp = p != null && p.ContainsKey("response") ? p["response"] as Dictionary<string, object> : null;
                                    string reqUrl = resp != null && resp.ContainsKey("url") ? Convert.ToString(resp["url"]) : string.Empty;
                                    if (reqUrl.IndexOf("/aweme/v1/web/search/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                        reqUrl.IndexOf("/aweme/v1/web/general/search", StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        string reqId = p.ContainsKey("requestId") ? Convert.ToString(p["requestId"]) : string.Empty;
                                        if (!string.IsNullOrWhiteSpace(reqId))
                                        {
                                            lock (lockObj) { searchRequestIds.Enqueue(reqId); }
                                        }
                                    }
                                }
                            }
                        }
                        catch
                        {
                            break;
                        }
                    }
                });

                Func<string, object, Task<Dictionary<string, object>>> sendCmd = async delegate(string method, object cmdParams)
                {
                    int id;
                    TaskCompletionSource<Dictionary<string, object>> tcs = new TaskCompletionSource<Dictionary<string, object>>();
                    lock (lockObj)
                    {
                        id = msgId++;
                        pending[id] = tcs;
                    }
                    Dictionary<string, object> req = new Dictionary<string, object>();
                    req["id"] = id;
                    req["method"] = method;
                    if (cmdParams != null) req["params"] = cmdParams;
                    string json = JsonHelper.Serialize(req, false);
                    byte[] bytes = Encoding.UTF8.GetBytes(json);
                    await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);

                    Task completed = await Task.WhenAny(tcs.Task, Task.Delay(6000, ct));
                    if (completed == tcs.Task) return tcs.Task.Result;
                    lock (lockObj) { pending.Remove(id); }
                    return null;
                };

                await sendCmd("Network.enable", new Dictionary<string, object>());
                await sendCmd("Runtime.enable", new Dictionary<string, object>());

                if (onStatus != null) onStatus("正在等待抖音搜索结果加载（如弹出登录或验证，请在浏览器窗口手动完成）...");

                int idleRounds = 0;
                int totalRounds = 0;
                int lastCount = 0;
                const int maxRounds = 90; // 最多等待约 3 分钟（给用户充裕时间手动登录/滑块）

                while (!ct.IsCancellationRequested && result.Videos.Count < targetCount && totalRounds < maxRounds)
                {
                    totalRounds++;

                    // 1. 消费所有已截获的抖音搜索接口响应 JSON
                    while (true)
                    {
                        string reqId = null;
                        lock (lockObj)
                        {
                            if (searchRequestIds.Count > 0) reqId = searchRequestIds.Dequeue();
                        }
                        if (string.IsNullOrWhiteSpace(reqId)) break;

                        Dictionary<string, object> bodyArgs = new Dictionary<string, object>();
                        bodyArgs["requestId"] = reqId;
                        Dictionary<string, object> bodyResp = await sendCmd("Network.getResponseBody", bodyArgs);
                        ParseSearchApiBody(bodyResp, tryAcceptVideo);
                    }

                    // 2. 通过只读 DOM 检测验证/登录弹窗并兜底提取页面视频链接
                    string jsInspect = @"
(function(){
  var bodyTxt = (document.body && document.body.innerText) ? document.body.innerText : '';
  var hasCaptcha = !!document.querySelector('[class*=""captcha""], [id*=""captcha""], iframe[src*=""verify""], .secsdk-captcha-drag-wrapper');
  var hasLoginModal = !!document.querySelector('[id*=""login-full-panel""], .login-mask-enter-done, [class*=""login-guide""]');
  var items = [];
  var seen = {};
  var links = document.querySelectorAll('a[href*=""/video/""], a[href*=""modal_id=""]');
  for (var i = 0; i < links.length; i++) {
    var a = links[i];
    var href = a.getAttribute('href') || '';
    var m = href.match(/(?:\/video\/|modal_id=)(\d{15,22})/);
    if (!m) continue;
    var vid = m[1];
    if (seen[vid]) continue;
    seen[vid] = true;
    var title = '';
    var img = a.querySelector('img');
    if (img && img.alt) title = img.alt;
    if (!title) {
      var card = a.closest('li') || a.parentElement;
      if (card) {
        var txt = (card.innerText || '').replace(/\s+/g, ' ').trim();
        if (txt.length > 2) title = txt.slice(0, 90);
      }
    }
    items.push({ id: vid, title: title });
  }
  return JSON.stringify({ hasCaptcha: hasCaptcha, hasLoginModal: hasLoginModal, count: items.length, items: items });
})()";
                    Dictionary<string, object> evalArgs = new Dictionary<string, object>();
                    evalArgs["expression"] = jsInspect;
                    evalArgs["returnByValue"] = true;
                    Dictionary<string, object> evalResp = await sendCmd("Runtime.evaluate", evalArgs);

                    bool waitingForUser = false;
                    int domLinkCount = 0;
                    string evalVal = ExtractEvalString(evalResp);
                    if (!string.IsNullOrWhiteSpace(evalVal))
                    {
                        Dictionary<string, object> info = JsonHelper.Deserialize<Dictionary<string, object>>(evalVal);
                        if (info != null)
                        {
                            bool hasCaptcha = info.ContainsKey("hasCaptcha") && Convert.ToBoolean(info["hasCaptcha"]);
                            bool hasLogin = info.ContainsKey("hasLoginModal") && Convert.ToBoolean(info["hasLoginModal"]);
                            domLinkCount = info.ContainsKey("count") ? Convert.ToInt32(info["count"]) : 0;
                            if (hasCaptcha || (hasLogin && domLinkCount == 0 && result.Videos.Count == 0))
                            {
                                waitingForUser = true;
                            }

                            ArrayList domItems = info.ContainsKey("items") ? info["items"] as ArrayList : null;
                            if (domItems != null)
                            {
                                for (int k = 0; k < domItems.Count; k++)
                                {
                                    Dictionary<string, object> d = domItems[k] as Dictionary<string, object>;
                                    if (d == null) continue;
                                    string vid = d.ContainsKey("id") ? Convert.ToString(d["id"]) : string.Empty;
                                    string title = d.ContainsKey("title") ? Convert.ToString(d["title"]) : string.Empty;
                                    tryAcceptVideo(vid, title, string.Empty, 0);
                                }
                            }
                        }
                    }

                    if (waitingForUser)
                    {
                        idleRounds = 0; // 等用户操作验证，不计超时
                        if (onStatus != null)
                        {
                            onStatus("检测到抖音需要登录或安全验证，请在弹出的浏览器窗口中手动完成，完成后软件将自动继续采集...");
                        }
                    }
                    else
                    {
                        if (onStatus != null)
                        {
                            onStatus(string.Format("正在自动采集“{0}”相关视频：已获取 {1} / {2} 个（跳过重复 {3} 个）...",
                                keyword, result.Videos.Count, targetCount, result.SkippedDuplicateCount));
                        }

                        if (result.Videos.Count > lastCount)
                        {
                            lastCount = result.Videos.Count;
                            idleRounds = 0;
                        }
                        else if (result.Videos.Count > 0 || domLinkCount > 0)
                        {
                            idleRounds++;
                        }

                        if (result.Videos.Count >= targetCount) break;
                        if (idleRounds >= 8 && result.Videos.Count > 0) break; // 连续多轮无新视频，说明已到底部

                        // 平滑向下滚动加载下一屏搜索结果
                        Dictionary<string, object> scrollArgs = new Dictionary<string, object>();
                        scrollArgs["expression"] = "window.scrollBy({ top: 760, behavior: 'smooth' });";
                        await sendCmd("Runtime.evaluate", scrollArgs);
                    }

                    await Task.Delay(2000, ct);
                }

                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None); } catch { }
            }
        }

        private static string ExtractEvalString(Dictionary<string, object> evalResp)
        {
            if (evalResp == null || !evalResp.ContainsKey("result")) return string.Empty;
            Dictionary<string, object> r1 = evalResp["result"] as Dictionary<string, object>;
            if (r1 == null || !r1.ContainsKey("result")) return string.Empty;
            Dictionary<string, object> r2 = r1["result"] as Dictionary<string, object>;
            if (r2 == null || !r2.ContainsKey("value")) return string.Empty;
            return Convert.ToString(r2["value"]);
        }

        private static void ParseSearchApiBody(Dictionary<string, object> bodyResp, Action<string, string, string, long> onVideo)
        {
            try
            {
                if (bodyResp == null || !bodyResp.ContainsKey("result")) return;
                Dictionary<string, object> r = bodyResp["result"] as Dictionary<string, object>;
                if (r == null || !r.ContainsKey("body")) return;
                string body = Convert.ToString(r["body"]);
                if (string.IsNullOrWhiteSpace(body)) return;

                Dictionary<string, object> root = JsonHelper.Deserialize<Dictionary<string, object>>(body);
                if (root == null || !root.ContainsKey("data")) return;
                ArrayList dataList = root["data"] as ArrayList;
                if (dataList == null) return;

                for (int i = 0; i < dataList.Count; i++)
                {
                    Dictionary<string, object> entry = dataList[i] as Dictionary<string, object>;
                    if (entry == null) continue;
                    Dictionary<string, object> aweme = entry.ContainsKey("aweme_info")
                        ? entry["aweme_info"] as Dictionary<string, object>
                        : entry;
                    if (aweme == null) continue;

                    string vid = aweme.ContainsKey("aweme_id") ? Convert.ToString(aweme["aweme_id"]) : string.Empty;
                    if (string.IsNullOrWhiteSpace(vid) || vid.Length < 15) continue;

                    // 跳过图文笔记（非视频）
                    if (aweme.ContainsKey("images") && aweme["images"] is ArrayList && ((ArrayList)aweme["images"]).Count > 0)
                    {
                        continue;
                    }

                    string desc = aweme.ContainsKey("desc") ? Convert.ToString(aweme["desc"]) : string.Empty;
                    string author = string.Empty;
                    if (aweme.ContainsKey("author") && aweme["author"] is Dictionary<string, object>)
                    {
                        Dictionary<string, object> aObj = (Dictionary<string, object>)aweme["author"];
                        if (aObj.ContainsKey("nickname")) author = Convert.ToString(aObj["nickname"]);
                    }
                    long likes = 0;
                    if (aweme.ContainsKey("statistics") && aweme["statistics"] is Dictionary<string, object>)
                    {
                        Dictionary<string, object> sObj = (Dictionary<string, object>)aweme["statistics"];
                        if (sObj.ContainsKey("digg_count"))
                        {
                            long.TryParse(Convert.ToString(sObj["digg_count"]), out likes);
                        }
                    }

                    onVideo(vid, desc, author, likes);
                }
            }
            catch
            {
            }
        }
    }
}
