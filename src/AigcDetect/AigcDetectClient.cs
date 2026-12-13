using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Sbnew.AigcDetect
{
    /// <summary>客户端参数。</summary>
    public sealed class AigcDetectOptions
    {
        /// <summary>API 根地址。生产环境与站点同源，自建 / 私有部署时传自己的地址。</summary>
        public string BaseUrl { get; set; } = "https://sbnew.top";

        /// <summary>单次 HTTP 请求超时。</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>自动轮询的间隔。</summary>
        public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

        /// <summary>单次等待任务终态的总时长上限，超时抛 TaskTimeoutException。</summary>
        public TimeSpan MaxPollTime { get; set; } = TimeSpan.FromSeconds(180);

        /// <summary>自定义 HttpClient（代理、连接池、测试桩由你接管）。</summary>
        public HttpClient? HttpClient { get; set; }
    }

    /// <summary>文本检测请求。IsMerge 不赋值表示走上游默认的粗粒度合并。</summary>
    public sealed class TextRequest
    {
        public TextRequest(string text)
        {
            Text = text ?? throw new ArgumentNullException(nameof(text));
        }

        /// <summary>待检测文本，上限 20000 字符（按 Unicode 字符计，不是字节）。</summary>
        public string Text { get; }

        /// <summary>
        /// 分段粒度，语义容易记反——false 才是细分段（每段独立置信度，
        /// 落在 SegmentLabels）；不赋值或 true 走粗粒度合并。
        /// </summary>
        public bool? IsMerge { get; set; }

        /// <summary>不传则自动生成。复用旧 Key 会直接返回上一次的任务。</summary>
        public string? IdempotencyKey { get; set; }

        /// <summary>true（默认）提交后自动轮询到终态。</summary>
        public bool Wait { get; set; } = true;

        /// <summary>任务失败时是否抛 TaskFailedException，默认 true。</summary>
        public bool RaiseOnFailure { get; set; } = true;

        /// <summary>本次等待的时长上限，覆盖客户端默认值。</summary>
        public TimeSpan? MaxPollTime { get; set; }
    }

    /// <summary>图片检测请求：ImageUrl 与 ImageBase64 二选一。</summary>
    public sealed class ImageRequest
    {
        private ImageRequest(string? imageUrl, string? imageBase64)
        {
            if (string.IsNullOrEmpty(imageUrl) == string.IsNullOrEmpty(imageBase64))
            {
                throw new ArgumentException("imageUrl 与 imageBase64 必须二选一");
            }

            ImageUrl = imageUrl;
            ImageBase64 = imageBase64;
        }

        /// <summary>图片公网地址（http / https）。</summary>
        public static ImageRequest FromUrl(string imageUrl)
        {
            return new ImageRequest(imageUrl, null);
        }

        /// <summary>
        /// 图片 Base64 编码（不含 data: 前缀也可）。
        /// 解码后需大于 300x300 像素、不超过 10MB，jpg/png/webp。
        /// </summary>
        public static ImageRequest FromBase64(string imageBase64)
        {
            return new ImageRequest(null, imageBase64);
        }

        public string? ImageUrl { get; }

        public string? ImageBase64 { get; }

        /// <summary>不传则自动生成。复用旧 Key 会直接返回上一次的任务。</summary>
        public string? IdempotencyKey { get; set; }

        /// <summary>true（默认）提交后自动轮询到终态。</summary>
        public bool Wait { get; set; } = true;

        /// <summary>任务失败时是否抛 TaskFailedException，默认 true。</summary>
        public bool RaiseOnFailure { get; set; } = true;

        /// <summary>本次等待的时长上限，覆盖客户端默认值。</summary>
        public TimeSpan? MaxPollTime { get; set; }
    }

    /// <summary>
    /// 客户端：提交、幂等重试、轮询与查询。
    ///
    /// <code>
    /// using Sbnew.AigcDetect;
    ///
    /// using var client = new AigcDetectClient("sk-zq-xxxx");
    /// DetectionTask task = await client.DetectTextAsync(new TextRequest("待检测的文本") { IsMerge = false });
    /// TextResult result = task.TextResult();
    /// Console.WriteLine(result.SoftmaxConfidence + " " + result.AiRatio);
    /// </code>
    ///
    /// 两个提交接口（DetectTextAsync / DetectImageAsync）默认内置完整流程：
    /// 1. 自动生成 Idempotency-Key（提交即扣费，网络重试复用同一个 Key，
    ///    服务端据此去重、不会重复扣费）；
    /// 2. 提交成功后自动轮询，直到 succeeded / failed，无需手写循环；
    /// 3. 任务失败时抛 TaskFailedException（可关），轮询超时抛 TaskTimeoutException。
    ///
    /// 需要自行控制轮询节奏时，用 SubmitTextAsync / SubmitImageAsync + GetTaskAsync。
    /// </summary>
    public sealed class AigcDetectClient : IDisposable
    {
        /// <summary>默认 API 根地址。</summary>
        public const string DefaultBaseUrl = "https://sbnew.top";

        /// <summary>提交请求的网络层重试次数（幂等键不变，服务端不会重复扣费）。</summary>
        private const int SubmitRetries = 2;

        private const string UserAgent = "aigc-detect-dotnet/0.1.0";

        /// <summary>
        /// 默认的 System.Text.Json 会把所有非 ASCII 字符转成 \uXXXX，中文文本会膨胀一倍多。
        /// 这里放开转义（JSON 里只有文本，不存在 HTML 注入场景）。
        /// </summary>
        private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        private readonly string _apiKey;
        private readonly string _baseUrl;
        private readonly TimeSpan _timeout;
        private readonly TimeSpan _pollInterval;
        private readonly TimeSpan _maxPollTime;
        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;
        private bool _disposed;

        /// <summary>创建客户端。apiKey 形如 sk-zq-xxxx，不能为空。</summary>
        public AigcDetectClient(string apiKey, AigcDetectOptions? options = null)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                throw new ArgumentException("apiKey 不能为空：在控制台「API 密钥」页创建", nameof(apiKey));
            }

            AigcDetectOptions settings = options ?? new AigcDetectOptions();
            _apiKey = apiKey;
            _baseUrl = (string.IsNullOrEmpty(settings.BaseUrl) ? DefaultBaseUrl : settings.BaseUrl).TrimEnd('/');
            _timeout = settings.Timeout;
            _pollInterval = settings.PollInterval;
            _maxPollTime = settings.MaxPollTime;

            if (settings.HttpClient != null)
            {
                _httpClient = settings.HttpClient;
                _ownsHttpClient = false;
            }
            else
            {
                // 超时交给每次请求的 CancellationTokenSource，避免 HttpClient.Timeout
                // 与调用方的 CancellationToken 相互干扰。
                _httpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                _ownsHttpClient = true;
            }
        }

        // ------------------------------------------------------------------
        // 高层 API：提交 + 自动等待
        // ------------------------------------------------------------------

        /// <summary>提交文本检测并等待结果（默认）。</summary>
        public Task<DetectionTask> DetectTextAsync(string text, CancellationToken cancellationToken = default)
        {
            return DetectTextAsync(new TextRequest(text), cancellationToken);
        }

        /// <summary>
        /// 提交文本检测并等待结果（默认）。
        ///
        /// 抛出：ValidationException（文本为空或超长，未扣费）、AuthenticationException、
        /// InsufficientBalanceException（余额不足，未扣费）、TaskFailedException（任务失败）、
        /// TaskTimeoutException（等待超时，任务不丢，可继续 GetTaskAsync）。
        /// </summary>
        public async Task<DetectionTask> DetectTextAsync(TextRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            DetectionTask task = await SubmitTextAsync(request, cancellationToken).ConfigureAwait(false);
            if (!request.Wait)
            {
                return task;
            }

            return await WaitForTaskAsync(task.TaskId, request.MaxPollTime, request.RaiseOnFailure, cancellationToken)
                .ConfigureAwait(false);
        }

        /// <summary>提交图片检测并等待结果（默认）。</summary>
        public async Task<DetectionTask> DetectImageAsync(ImageRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            DetectionTask task = await SubmitImageAsync(request, cancellationToken).ConfigureAwait(false);
            if (!request.Wait)
            {
                return task;
            }

            return await WaitForTaskAsync(task.TaskId, request.MaxPollTime, request.RaiseOnFailure, cancellationToken)
                .ConfigureAwait(false);
        }

        // ------------------------------------------------------------------
        // 低层 API：只提交 / 只查询 / 只等待
        // ------------------------------------------------------------------

        /// <summary>提交文本检测，立即返回 pending / running 状态的任务，不等待结果。</summary>
        public Task<DetectionTask> SubmitTextAsync(TextRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            object body;
            if (request.IsMerge.HasValue)
            {
                body = new { text = request.Text, is_merge = request.IsMerge.Value };
            }
            else
            {
                body = new { text = request.Text };
            }

            return SubmitAsync("/v1/text/classify", body, request.IdempotencyKey, cancellationToken);
        }

        /// <summary>提交图片检测，立即返回任务，不等待结果。</summary>
        public Task<DetectionTask> SubmitImageAsync(ImageRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            object body;
            if (!string.IsNullOrEmpty(request.ImageUrl))
            {
                body = new { image_url = request.ImageUrl };
            }
            else
            {
                body = new { image_base64 = request.ImageBase64 };
            }

            return SubmitAsync("/v1/image/classify", body, request.IdempotencyKey, cancellationToken);
        }

        /// <summary>查询单个任务的当前状态与结果。幂等 GET，可无限次调用。</summary>
        public async Task<DetectionTask> GetTaskAsync(string taskId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(taskId))
            {
                throw new ArgumentException("taskId 不能为空", nameof(taskId));
            }

            JsonElement data = await SendAsync(
                HttpMethod.Get,
                "/v1/tasks/" + Uri.EscapeDataString(taskId),
                null,
                null,
                null,
                cancellationToken).ConfigureAwait(false);

            return JsonMapping.ToTask(data);
        }

        /// <summary>
        /// 轮询任务直到终态。
        ///
        /// 失败任务默认抛 TaskFailedException；raiseOnFailure 为 false 时返回
        /// status="failed" 的任务，由调用方自行处理。
        /// </summary>
        public async Task<DetectionTask> WaitForTaskAsync(
            string taskId,
            TimeSpan? maxPollTime = null,
            bool raiseOnFailure = true,
            CancellationToken cancellationToken = default)
        {
            TimeSpan budget = maxPollTime ?? _maxPollTime;
            Stopwatch stopwatch = Stopwatch.StartNew();

            while (true)
            {
                DetectionTask task = await GetTaskAsync(taskId, cancellationToken).ConfigureAwait(false);
                if (task.IsDone)
                {
                    if (task.IsFailed && raiseOnFailure)
                    {
                        throw new TaskFailedException(
                            $"任务 {taskId} 失败：{task.ErrorCode} {task.ErrorMsg}",
                            task.ErrorCode ?? string.Empty,
                            taskId);
                    }

                    return task;
                }

                if (stopwatch.Elapsed >= budget)
                {
                    throw new TaskTimeoutException(taskId, stopwatch.Elapsed);
                }

                await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>分页查询调用记录，响应含 total（判断有没有下一页不要靠数条数）。</summary>
        public async Task<UsagePage> ListUsageAsync(int limit = 20, int offset = 0, CancellationToken cancellationToken = default)
        {
            string query = "?limit=" + limit.ToString() + "&offset=" + offset.ToString();
            JsonElement data = await SendAsync(
                HttpMethod.Get, "/v1/usage", null, query, null, cancellationToken).ConfigureAwait(false);

            return JsonMapping.ToUsagePage(data);
        }

        /// <summary>查询当前计价规则（公开接口，Key 无效也能调用）。</summary>
        public async Task<IReadOnlyList<PricingRule>> GetPricingAsync(CancellationToken cancellationToken = default)
        {
            JsonElement data = await SendAsync(
                HttpMethod.Get, "/v1/pricing", null, null, null, cancellationToken).ConfigureAwait(false);

            var rules = new List<PricingRule>();
            if (data.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in data.EnumerateArray())
                {
                    rules.Add(JsonMapping.ToPricingRule(item));
                }
            }

            return rules;
        }

        /// <summary>释放内部创建的 HttpClient（外部传入的不动）。</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            if (_ownsHttpClient)
            {
                _httpClient.Dispose();
            }

            _disposed = true;
        }

        // ------------------------------------------------------------------
        // 内部实现
        // ------------------------------------------------------------------

        /// <summary>
        /// 带网络重试的提交：重试复用同一 Idempotency-Key，服务端返回同一任务。
        ///
        /// 只有超时 / 连接失败会重试——请求确实没有到达或没有得到响应，幂等键才能兜底。
        /// HTTP 4xx/5xx 是服务端的明确答复，重试没有意义。
        /// </summary>
        private async Task<DetectionTask> SubmitAsync(
            string path,
            object body,
            string? idempotencyKey,
            CancellationToken cancellationToken)
        {
            string key = string.IsNullOrEmpty(idempotencyKey)
                ? "net-" + Guid.NewGuid().ToString("N")
                : idempotencyKey;

            var headers = new Dictionary<string, string> { { "Idempotency-Key", key } };

            AigcDetectException? lastError = null;
            for (int attempt = 0; attempt <= SubmitRetries; attempt++)
            {
                try
                {
                    JsonElement data = await SendAsync(
                        HttpMethod.Post, path, body, null, headers, cancellationToken).ConfigureAwait(false);

                    return JsonMapping.ToTask(data);
                }
                catch (NetworkException error)
                {
                    lastError = error;
                    await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                }
            }

            throw new AigcDetectException(
                $"提交失败（已重试 {SubmitRetries} 次）：{lastError?.Message}");
        }

        /// <summary>
        /// 发请求并解包统一响应体 {code, message, data}。
        ///
        /// 成功（code == "ok"）返回 data；否则按 HTTP 状态码映射异常。
        /// 带错误响应的 HTTP 状态由服务端保证与 code 一致，但这里以响应体为准解析，
        /// 避免个别网关把 4xx/5xx 改写成自己的 HTML 错误页时误判成功。
        /// </summary>
        private async Task<JsonElement> SendAsync(
            HttpMethod method,
            string path,
            object? body,
            string? query,
            IDictionary<string, string>? headers,
            CancellationToken cancellationToken)
        {
            string url = _baseUrl + path + (query ?? string.Empty);

            using var request = new HttpRequestMessage(method, url);
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _apiKey);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            if (headers != null)
            {
                foreach (KeyValuePair<string, string> header in headers)
                {
                    request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            if (body != null)
            {
                string json = JsonSerializer.Serialize(body, SerializerOptions);
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            using var timeoutCts = new CancellationTokenSource(_timeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            HttpResponseMessage response;
            try
            {
                response = await _httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseContentRead, linkedCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new NetworkException($"网络错误：请求超时（{_timeout.TotalSeconds:F0}s）");
            }
            catch (HttpRequestException error)
            {
                throw new NetworkException("网络错误：" + error.Message, error);
            }

            using (response)
            {
                int status = (int)response.StatusCode;
                string raw = await response.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);
                return ParseResponse(status, raw);
            }
        }

        private static JsonElement ParseResponse(int status, string raw)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(raw);
            }
            catch (JsonException)
            {
                if (IsOk(status))
                {
                    throw new AigcDetectException($"响应不是合法 JSON（HTTP {status}）", string.Empty, status);
                }

                throw ErrorMapper.FromHttp(status, "bad_gateway", Snippet(raw));
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    throw new AigcDetectException($"响应格式不正确（HTTP {status}）", string.Empty, status);
                }

                string code = JsonMapping.ReadString(root, "code") ?? string.Empty;
                if (code == "ok")
                {
                    if (root.TryGetProperty("data", out JsonElement data))
                    {
                        return data.Clone();
                    }

                    return default;
                }

                string message = JsonMapping.ReadString(root, "message") ?? string.Empty;
                if (IsOk(status))
                {
                    // HTTP 2xx 但 code 不是 ok：异常状态，不要吞
                    throw new AigcDetectException(
                        message.Length > 0 ? message : "请求失败", code, status);
                }

                throw ErrorMapper.FromHttp(status, code, message);
            }
        }

        private static bool IsOk(int status)
        {
            return status >= 200 && status < 300;
        }

        private static string Snippet(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return string.Empty;
            }

            return raw.Length > 200 ? raw.Substring(0, 200) : raw;
        }
    }
}
