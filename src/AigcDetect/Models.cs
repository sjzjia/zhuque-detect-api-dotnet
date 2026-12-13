using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Sbnew.AigcDetect
{
    /// <summary>任务状态（与服务端状态机一致）。</summary>
    public static class TaskStatus
    {
        public const string Pending = "pending";
        public const string Running = "running";
        public const string Succeeded = "succeeded";
        public const string Failed = "failed";
    }

    /// <summary>
    /// 文本分段检测结果。
    /// </summary>
    public sealed class SegmentLabel
    {
        /// <summary>人工</summary>
        public const int LabelHuman = 0;

        /// <summary>AI</summary>
        public const int LabelAi = 1;

        /// <summary>疑似 AI</summary>
        public const int LabelSuspected = 2;

        public SegmentLabel(string text, int label, double conf, int order, IReadOnlyList<int>? position)
        {
            Text = text;
            Label = label;
            Conf = conf;
            Order = order;
            Position = position == null ? Array.Empty<int>() : System.Linq.Enumerable.ToArray(position);
        }

        /// <summary>分段原文</summary>
        public string Text { get; }

        /// <summary>标签，见 LabelHuman / LabelAi / LabelSuspected</summary>
        public int Label { get; }

        /// <summary>该分段的置信度</summary>
        public double Conf { get; }

        /// <summary>分段序号</summary>
        public int Order { get; }

        /// <summary>
        /// [start, length]：第一项是全文中的起始位置（按 Unicode 字符计），
        /// 第二项是段长——不是结束下标。
        /// </summary>
        public IReadOnlyList<int> Position { get; }

        /// <summary>分段在全文中的起始位置（按 Unicode 字符计）。</summary>
        public int Start => Position.Count > 0 ? Position[0] : 0;

        /// <summary>分段长度（不是结束下标）。</summary>
        public int Length => Position.Count > 1 ? Position[1] : 0;

        /// <summary>标签中文名：人工 / AI / 疑似AI；未知标签返回"未知"。</summary>
        public string LabelName => Label switch
        {
            LabelHuman => "人工",
            LabelAi => "AI",
            LabelSuspected => "疑似AI",
            _ => "未知",
        };
    }

    /// <summary>文本检测结果（任务 succeeded 后 result 字段的结构）。</summary>
    public sealed class TextResult
    {
        public TextResult(
            string status,
            double softmaxConfidence,
            double ratioConfidence,
            IReadOnlyDictionary<string, double> labelsRatio,
            IReadOnlyList<SegmentLabel> segmentLabels,
            string? msg)
        {
            Status = status;
            SoftmaxConfidence = softmaxConfidence;
            RatioConfidence = ratioConfidence;
            LabelsRatio = labelsRatio;
            SegmentLabels = segmentLabels;
            Msg = msg;
        }

        /// <summary>上游状态，成功为 "success"。</summary>
        public string Status { get; }

        /// <summary>模型对整篇文本的分类置信度。</summary>
        public double SoftmaxConfidence { get; }

        /// <summary>与分段标签占比相关的整体置信度。</summary>
        public double RatioConfidence { get; }

        /// <summary>
        /// 标签占比，键是字符串数字（"0"/"1"/"2"），全部值相加为 1。
        /// 实际出现哪几个键取决于本次检测命中了哪些标签，不要假设固定两个键。
        /// </summary>
        public IReadOnlyDictionary<string, double> LabelsRatio { get; }

        /// <summary>分段标注，IsMerge=false 时为细分段。</summary>
        public IReadOnlyList<SegmentLabel> SegmentLabels { get; }

        /// <summary>上游附加信息，可能为 null。</summary>
        public string? Msg { get; }

        /// <summary>LabelsRatio 里 AI（含疑似）的合计占比；缺失的键按 0 计。</summary>
        public double AiRatio
        {
            get
            {
                double ai = LabelsRatio.TryGetValue("1", out double one) ? one : 0;
                double suspected = LabelsRatio.TryGetValue("2", out double two) ? two : 0;
                return ai + suspected;
            }
        }
    }

    /// <summary>
    /// 图片检测结果：AI 生成置信度。
    /// 上游把置信度放在 result.data.confidence，这里摊平成 Confidence。
    /// </summary>
    public sealed class ImageResult
    {
        public ImageResult(string status, double confidence, string? message)
        {
            Status = status;
            Confidence = confidence;
            Message = message;
        }

        /// <summary>上游状态，成功为 "success"。</summary>
        public string Status { get; }

        /// <summary>AI 生成置信度。</summary>
        public double Confidence { get; }

        /// <summary>上游附加信息，可能为 null。</summary>
        public string? Message { get; }
    }

    /// <summary>
    /// 检测任务。提交接口立即返回，succeeded / failed 是终态。
    ///
    /// 名字带 Detection 前缀是为了避免与 System.Threading.Tasks.Task 冲突——
    /// 否则凡是同时引用了两个命名空间的文件都会出现 CS0104 歧义。
    ///
    /// cost 保持十进制字符串（如 "0.0100"，单位元）：服务端用 DECIMAL 存储并
    /// 原样输出，转成 double 会引入二进制浮点误差，做账时再四舍五入就对不上。
    /// </summary>
    public sealed class DetectionTask
    {
        public DetectionTask(
            string taskId,
            string provider,
            string status,
            string cost,
            JsonElement? result,
            string? errorCode,
            string? errorMsg,
            long? latencyMs,
            string? createdAt,
            string? finishedAt)
        {
            TaskId = taskId;
            Provider = provider;
            Status = status;
            Cost = cost;
            Result = result;
            ErrorCode = errorCode;
            ErrorMsg = errorMsg;
            LatencyMs = latencyMs;
            CreatedAt = createdAt;
            FinishedAt = finishedAt;
        }

        public string TaskId { get; }

        /// <summary>"zhuque-text" 或 "zhuque-image"。</summary>
        public string Provider { get; }

        /// <summary>pending / running / succeeded / failed。</summary>
        public string Status { get; }

        /// <summary>本次实际扣费，十进制字符串，单位元（如 "0.0100"）。</summary>
        public string Cost { get; }

        /// <summary>终态前为 null；succeeded 后为结果 JSON。</summary>
        public JsonElement? Result { get; }

        /// <summary>失败时的错误码（如 "timeout"），成功时为 null。</summary>
        public string? ErrorCode { get; }

        /// <summary>失败时的错误描述。</summary>
        public string? ErrorMsg { get; }

        /// <summary>服务端处理耗时（毫秒）。</summary>
        public long? LatencyMs { get; }

        /// <summary>RFC3339 创建时间字符串。</summary>
        public string? CreatedAt { get; }

        /// <summary>RFC3339 结束时间字符串。</summary>
        public string? FinishedAt { get; }

        /// <summary>是否已到终态（succeeded / failed）。</summary>
        public bool IsDone => IsSucceeded || IsFailed;

        /// <summary>是否成功终态。</summary>
        public bool IsSucceeded => Status == TaskStatus.Succeeded;

        /// <summary>是否失败终态。</summary>
        public bool IsFailed => Status == TaskStatus.Failed;

        /// <summary>按文本任务解析结果；任务未成功或结果为空时抛 AigcDetectException。</summary>
        public TextResult TextResult()
        {
            if (!IsSucceeded || Result == null)
            {
                throw new AigcDetectException($"任务 {TaskId} 没有成功结果（status={Status}）");
            }

            return JsonMapping.ParseTextResult(Result.Value);
        }

        /// <summary>按图片任务解析结果；任务未成功或结果为空时抛 AigcDetectException。</summary>
        public ImageResult ImageResult()
        {
            if (!IsSucceeded || Result == null)
            {
                throw new AigcDetectException($"任务 {TaskId} 没有成功结果（status={Status}）");
            }

            return JsonMapping.ParseImageResult(Result.Value);
        }
    }

    /// <summary>计价规则，来自 GET /v1/pricing。</summary>
    public sealed class PricingRule
    {
        public PricingRule(
            string provider,
            string chargeMode,
            int unitSize,
            string unitPrice,
            string minCharge,
            int enabled,
            string? updatedAt)
        {
            Provider = provider;
            ChargeMode = chargeMode;
            UnitSize = unitSize;
            UnitPrice = unitPrice;
            MinCharge = minCharge;
            Enabled = enabled;
            UpdatedAt = updatedAt;
        }

        public string Provider { get; }

        /// <summary>per_unit（按量：每 UnitSize 个字符/张收 UnitPrice）或 per_call（按次）。</summary>
        public string ChargeMode { get; }

        public int UnitSize { get; }

        /// <summary>单价（元），十进制字符串。</summary>
        public string UnitPrice { get; }

        /// <summary>保底价（元），十进制字符串；实际扣费 max(MinCharge, 应收)。</summary>
        public string MinCharge { get; }

        /// <summary>1 启用 / 0 停用。</summary>
        public int Enabled { get; }

        public string? UpdatedAt { get; }
    }

    /// <summary>GET /v1/usage 的一页调用记录。</summary>
    public sealed class UsagePage
    {
        public UsagePage(IReadOnlyList<DetectionTask> list, int total, int limit, int offset)
        {
            List = list;
            Total = total;
            Limit = limit;
            Offset = offset;
        }

        /// <summary>本页调用记录。</summary>
        public IReadOnlyList<DetectionTask> List { get; }

        /// <summary>总条数；判断有没有下一页不要靠数条数。</summary>
        public int Total { get; }

        public int Limit { get; }

        public int Offset { get; }
    }
}
