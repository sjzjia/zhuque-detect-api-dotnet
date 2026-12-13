using System;
using System.IO;
using System.Threading.Tasks;

using Sbnew.AigcDetect;

/// <summary>
/// 图片检测示例：URL 与 Base64 两种传参。
///
/// 跑法：
///   set AIGC_DETECT_API_KEY=sk-zq-xxxx          # Windows
///   export AIGC_DETECT_API_KEY=sk-zq-xxxx       # macOS / Linux
///   dotnet run --project examples/DetectImage https://example.com/a.png
///   dotnet run --project examples/DetectImage ./local.png
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        string? apiKey = Environment.GetEnvironmentVariable("AIGC_DETECT_API_KEY");
        if (string.IsNullOrEmpty(apiKey))
        {
            Console.Error.WriteLine("请先设置环境变量 AIGC_DETECT_API_KEY");
            return 1;
        }

        if (args.Length < 1)
        {
            Console.Error.WriteLine("用法: dotnet run --project examples/DetectImage <图片 URL 或本地路径>");
            return 1;
        }

        using var client = new AigcDetectClient(apiKey);

        string target = args[0];
        ImageRequest request;
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            request = ImageRequest.FromUrl(target);
        }
        else
        {
            string base64 = Convert.ToBase64String(File.ReadAllBytes(target));
            request = ImageRequest.FromBase64(base64);
        }

        DetectionTask task = await client.DetectImageAsync(request);

        Console.WriteLine($"task_id:      {task.TaskId}");
        Console.WriteLine($"扣费:         {task.Cost} 元");
        Console.WriteLine($"AI 生成置信度: {task.ImageResult().Confidence}");
        return 0;
    }
}
