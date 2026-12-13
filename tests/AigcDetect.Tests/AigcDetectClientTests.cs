using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Sbnew.AigcDetect;

using Xunit;

namespace Sbnew.AigcDetect.Tests
{
    /// <summary>按顺序返回预设响应、并记录请求的 HttpMessageHandler 桩。</summary>
    internal sealed class StubHandler : HttpMessageHandler
    {
        private readonly List<(HttpStatusCode Status, string Body)> _responses;
        private int _index;

        public StubHandler(params (HttpStatusCode Status, string Body)[] responses)
        {
            _responses = responses.ToList();
        }

        public List<HttpRequestMessage> Requests { get; } = new List<HttpRequestMessage>();

        public List<string> Bodies { get; } = new List<string>();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content == null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            Requests.Add(request);

            (HttpStatusCode Status, string Body) response =
                _responses[Math.Min(_index, _responses.Count - 1)];
            _index++;

            return new HttpResponseMessage(response.Status)
            {
                Content = new StringContent(response.Body, Encoding.UTF8, "application/json"),
            };
        }
    }

    /// <summary>第一次请求抛 HttpRequestException，验证提交重试。</summary>
    internal sealed class FlakyHandler : HttpMessageHandler
    {
        private readonly string _body;

        public FlakyHandler(string body)
        {
            _body = body;
        }

        public int Calls { get; private set; }

        public List<string?> Keys { get; } = new List<string?>();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Keys.Add(request.Headers.TryGetValues("Idempotency-Key", out IEnumerable<string>? values)
                ? values.First()
                : null);

            if (Calls == 1)
            {
                throw new HttpRequestException("connection reset by peer");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json"),
            });
        }
    }

    public class AigcDetectClientTests
    {
        private const string TextResultJson = "{\"status\":\"success\",\"softmax_confidence\":0.93,"
            + "\"ratio_confidence\":0.87,\"labels_ratio\":{\"0\":0.3,\"1\":0.55,\"2\":0.15},"
            + "\"segment_labels\":["
            + "{\"text\":\"第一段\",\"label\":0,\"conf\":0.91,\"order\":0,\"position\":[0,3]},"
            + "{\"text\":\"第二段\",\"label\":1,\"conf\":0.88,\"order\":1,\"position\":[3,3]}]}";

        private static string TaskJson(string status, string? result = null, string? errorCode = null)
        {
            string resultJson = result ?? "null";
            string errorJson = errorCode == null
                ? string.Empty
                : ",\"error_code\":\"" + errorCode + "\",\"error_msg\":\"boom\"";

            return "{\"task_id\":\"01TEST\",\"provider\":\"zhuque-text\",\"status\":\"" + status + "\","
                + "\"cost\":\"0.0100\",\"result\":" + resultJson + ",\"latency_ms\":1200,"
                + "\"created_at\":\"2026-10-16T10:00:00+08:00\","
                + "\"finished_at\":\"2026-10-16T10:00:02+08:00\"" + errorJson + "}";
        }

        private static string Ok(string dataJson)
        {
            return "{\"code\":\"ok\",\"data\":" + dataJson + "}";
        }

        private static AigcDetectClient CreateClient(HttpMessageHandler handler, TimeSpan? pollInterval = null)
        {
            return new AigcDetectClient("sk-zq-test", new AigcDetectOptions
            {
                BaseUrl = "https://example.test",
                HttpClient = new HttpClient(handler),
                PollInterval = pollInterval ?? TimeSpan.Zero,
                Timeout = TimeSpan.FromSeconds(5),
            });
        }

        [Fact]
        public async Task DetectTextFullFlow()
        {
            var handler = new StubHandler(
                (HttpStatusCode.OK, Ok(TaskJson("pending"))),
                (HttpStatusCode.OK, Ok(TaskJson("succeeded", TextResultJson))));

            using AigcDetectClient client = CreateClient(handler);
            DetectionTask task = await client.DetectTextAsync(new TextRequest("测试文本") { IsMerge = false });

            Assert.True(task.IsSucceeded);
            Assert.Equal("0.0100", task.Cost);
            Assert.Equal("01TEST", task.TaskId);

            TextResult result = task.TextResult();
            Assert.Equal(0.93, result.SoftmaxConfidence, 9);
            Assert.Equal(0.15, result.LabelsRatio["2"], 9);
            Assert.Equal(0.70, result.AiRatio, 6);
            Assert.Equal(2, result.SegmentLabels.Count);
            Assert.Equal("人工", result.SegmentLabels[0].LabelName);
            Assert.Equal(3, result.SegmentLabels[1].Start);
            Assert.Equal(3, result.SegmentLabels[1].Length);

            Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
            Assert.EndsWith("/v1/text/classify", handler.Requests[0].RequestUri!.ToString());
            string key = handler.Requests[0].Headers.GetValues("Idempotency-Key").First();
            Assert.StartsWith("net-", key);

            using JsonDocument body = JsonDocument.Parse(handler.Bodies[0]);
            Assert.Equal("测试文本", body.RootElement.GetProperty("text").GetString());
            Assert.False(body.RootElement.GetProperty("is_merge").GetBoolean());

            Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
            Assert.EndsWith("/v1/tasks/01TEST", handler.Requests[1].RequestUri!.ToString());
        }

        [Fact]
        public async Task FailedTaskRaises()
        {
            var handler = new StubHandler(
                (HttpStatusCode.OK, Ok(TaskJson("pending"))),
                (HttpStatusCode.OK, Ok(TaskJson("failed", null, "timeout"))));

            using AigcDetectClient client = CreateClient(handler);
            TaskFailedException error = await Assert.ThrowsAsync<TaskFailedException>(
                () => client.DetectTextAsync("测试文本"));

            Assert.Equal("01TEST", error.TaskId);
            Assert.Equal("timeout", error.ErrorCode);
        }

        [Fact]
        public async Task FailedTaskCanBeReturned()
        {
            var handler = new StubHandler(
                (HttpStatusCode.OK, Ok(TaskJson("pending"))),
                (HttpStatusCode.OK, Ok(TaskJson("failed", null, "timeout"))));

            using AigcDetectClient client = CreateClient(handler);
            DetectionTask task = await client.DetectTextAsync(new TextRequest("测试文本") { RaiseOnFailure = false });

            Assert.True(task.IsFailed);
            Assert.Equal("timeout", task.ErrorCode);
        }

        [Fact]
        public async Task IsMergeOmittedByDefault()
        {
            var handler = new StubHandler((HttpStatusCode.OK, Ok(TaskJson("pending"))));
            using AigcDetectClient client = CreateClient(handler);

            await client.SubmitTextAsync(new TextRequest("文本"));

            Assert.Equal("{\"text\":\"文本\"}", handler.Bodies[0]);
        }

        [Fact]
        public async Task PollTimeoutKeepsTaskId()
        {
            var handler = new StubHandler((HttpStatusCode.OK, Ok(TaskJson("pending"))));
            using AigcDetectClient client = CreateClient(handler);

            TaskTimeoutException error = await Assert.ThrowsAsync<TaskTimeoutException>(
                () => client.DetectTextAsync(new TextRequest("文本") { MaxPollTime = TimeSpan.Zero }));

            Assert.Equal("01TEST", error.TaskId);
        }

        [Fact]
        public void ImageRequestRequiresExactlyOneSource()
        {
            Assert.Throws<ArgumentException>(() => ImageRequest.FromUrl(string.Empty));
            Assert.Throws<ArgumentException>(() => ImageRequest.FromBase64(string.Empty));
            Assert.NotNull(ImageRequest.FromUrl("https://a.com/1.png"));
            Assert.NotNull(ImageRequest.FromBase64("aGVsbG8="));
        }

        [Fact]
        public async Task ImageResultReadsNestedConfidence()
        {
            const string payload = "{\"task_id\":\"01IMG\",\"provider\":\"zhuque-image\",\"status\":\"succeeded\","
                + "\"cost\":\"0.0200\",\"result\":{\"status\":\"success\",\"data\":{\"confidence\":0.77}}}";

            var handler = new StubHandler((HttpStatusCode.OK, Ok(payload)));
            using AigcDetectClient client = CreateClient(handler);

            ImageRequest request = ImageRequest.FromUrl("https://a.com/1.png");
            request.Wait = false;
            DetectionTask task = await client.DetectImageAsync(request);

            Assert.Equal(0.77, task.ImageResult().Confidence, 9);
            Assert.Contains("image_url", handler.Bodies[0]);
        }

        [Fact]
        public async Task InsufficientBalanceMapsToSpecificException()
        {
            var handler = new StubHandler((HttpStatusCode.PaymentRequired,
                "{\"code\":\"insufficient_balance\",\"message\":\"余额不足，请先充值\"}"));

            using AigcDetectClient client = CreateClient(handler);

            InsufficientBalanceException error = await Assert.ThrowsAsync<InsufficientBalanceException>(
                () => client.SubmitTextAsync(new TextRequest("文本")));

            Assert.Equal(402, error.HttpStatus);
            Assert.Equal("insufficient_balance", error.ErrorCode);
        }

        [Fact]
        public async Task HtmlErrorPageFallsBackToServerException()
        {
            var handler = new StubHandler((HttpStatusCode.BadGateway, "<html>Bad Gateway</html>"));
            using AigcDetectClient client = CreateClient(handler);

            await Assert.ThrowsAsync<ServerException>(() => client.GetTaskAsync("01TEST"));
        }

        [Fact]
        public async Task SubmitRetryReusesIdempotencyKey()
        {
            var handler = new FlakyHandler(Ok(TaskJson("pending")));
            using AigcDetectClient client = CreateClient(handler);

            DetectionTask task = await client.SubmitTextAsync(new TextRequest("文本"));

            Assert.Equal("01TEST", task.TaskId);
            Assert.Equal(2, handler.Calls);
            Assert.Equal(handler.Keys[0], handler.Keys[1]);
            Assert.False(string.IsNullOrEmpty(handler.Keys[0]));
        }

        [Fact]
        public async Task UsageAndPricingAreParsed()
        {
            var handler = new StubHandler(
                (HttpStatusCode.OK, Ok("{\"list\":[" + TaskJson("succeeded") + "],\"total\":1,\"limit\":5,\"offset\":10}")),
                (HttpStatusCode.OK, Ok("[{\"provider\":\"zhuque-text\",\"charge_mode\":\"per_unit\","
                    + "\"unit_size\":1000,\"unit_price\":\"0.0100\",\"min_charge\":\"0.0100\",\"enabled\":1,"
                    + "\"updated_at\":\"2026-10-01T00:00:00+08:00\"}]")));

            using AigcDetectClient client = CreateClient(handler);

            UsagePage usage = await client.ListUsageAsync(5, 10);
            Assert.Equal(1, usage.Total);
            Assert.Equal("01TEST", usage.List[0].TaskId);
            Assert.EndsWith("/v1/usage?limit=5&offset=10", handler.Requests[0].RequestUri!.ToString());

            IReadOnlyList<PricingRule> pricing = await client.GetPricingAsync();
            Assert.Single(pricing);
            Assert.Equal("per_unit", pricing[0].ChargeMode);
            Assert.Equal("0.0100", pricing[0].UnitPrice);
        }

        [Fact]
        public void CostStaysString()
        {
            using JsonDocument document = JsonDocument.Parse(TaskJson("succeeded"));
            DetectionTask task = JsonMapping.ToTask(document.RootElement);

            Assert.Equal("0.0100", task.Cost);
        }

        [Fact]
        public void ParsingMissingResultThrows()
        {
            using JsonDocument document = JsonDocument.Parse(TaskJson("pending"));
            DetectionTask task = JsonMapping.ToTask(document.RootElement);

            Assert.Throws<AigcDetectException>(() => task.TextResult());
        }
    }
}
