using System;
using System.Threading.Tasks;

using Sbnew.AigcDetect;

/// <summary>
/// 文本检测示例：三分类分段标注 + 标签占比。
///
/// 跑法：
///   set AIGC_DETECT_API_KEY=sk-zq-xxxx          # Windows
///   export AIGC_DETECT_API_KEY=sk-zq-xxxx       # macOS / Linux
///   dotnet run --project examples/DetectText
/// </summary>
internal static class Program
{
    private const string Text = "大模型的输出有一个典型特征：句式均匀、缺少具体细节。\n"
        + "而这一段是人随手写的——今天早上出门的时候，楼下的猫又蹲在快递柜上面，\n"
        + "看见我也不跑，就那么看着，好像我欠它一条小鱼干。";

    private static async Task<int> Main()
    {
        string? apiKey = Environment.GetEnvironmentVariable("AIGC_DETECT_API_KEY");
        if (string.IsNullOrEmpty(apiKey))
        {
            Console.Error.WriteLine("请先设置环境变量 AIGC_DETECT_API_KEY");
            return 1;
        }

        using var client = new AigcDetectClient(apiKey);

        // IsMerge = false 得到细分段：每段独立置信度，落在 SegmentLabels
        DetectionTask task = await client.DetectTextAsync(new TextRequest(Text) { IsMerge = false });
        TextResult result = task.TextResult();

        Console.WriteLine($"task_id:          {task.TaskId}");
        Console.WriteLine($"扣费:             {task.Cost} 元");
        Console.WriteLine($"整体置信度:       softmax={result.SoftmaxConfidence}  ratio={result.RatioConfidence}");
        Console.WriteLine($"标签占比:         {string.Join(", ", result.LabelsRatio)}");
        Console.WriteLine($"AI（含疑似）合计: {result.AiRatio:P0}");
        Console.WriteLine(new string('-', 50));

        foreach (SegmentLabel segment in result.SegmentLabels)
        {
            // Position 是 [start, length]，第二项是段长不是结束下标
            int start = Math.Min(segment.Start, Text.Length);
            int end = Math.Min(segment.Start + segment.Length, Text.Length);
            Console.WriteLine($"  [{segment.LabelName} conf={segment.Conf:F2}] {Text.Substring(start, end - start)}");
        }

        return 0;
    }
}
