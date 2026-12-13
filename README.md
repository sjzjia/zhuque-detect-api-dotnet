<div align="center">

# aigc-detect

**AIGC 检测 API 的 .NET SDK —— 文本 / 图片 AI 生成内容检测**

提交 · 幂等重试 · 自动轮询 · 结果解析 · 错误分类，几行代码拿到检测结果

[![.NET](https://img.shields.io/badge/.NET-8.0+-512BD4?style=flat-square&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com)
[![NuGet](https://img.shields.io/badge/NuGet-Sbnew.AigcDetect-004880?style=flat-square&logo=nuget&logoColor=white)](https://www.nuget.org/packages/Sbnew.AigcDetect)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow?style=flat-square)](LICENSE)

[官网与在线体验](https://sbnew.top) · [接口文档](https://sbnew.top/docs) · [获取 API Key](https://sbnew.top/console/keys)

</div>

## 这是什么

这是 [sbnew.top](https://sbnew.top) 提供的 AIGC 检测 API 的 .NET 客户端。它把「提交检测 → 轮询结果」的异步流程、幂等重试与错误处理封装好，你只需要关心检测结果本身：

- **AI 文本检测**：三分类逐段标注（人工 / AI / 疑似 AI），返回整体置信度与每段在原文中的位置
- **AI 图片检测**：返回 AI 生成置信度，支持公网 URL 与 Base64 两种传参

> **声明**：本 SDK 对接的是 [sbnew.top](https://sbnew.top) 的第三方接口服务。该服务不是腾讯官方产品，也不代表腾讯；它基于腾讯云 EdgeOne（Makers Model Pro AI 网关）接入的朱雀 AIGC 检测能力，在其之上实现了 API Key 鉴权、异步任务队列、按量计费与用量查询。

## 安装

```bash
dotnet add package Sbnew.AigcDetect
```

要求 .NET 8.0 及以上，**零第三方依赖**（只用 `HttpClient` 与 `System.Text.Json`）。

> 模型类叫 `DetectionTask` 而不是 `Task`：后者会和 `System.Threading.Tasks.Task` 撞名，凡是同时引用两个命名空间的文件都会编译报 CS0104 歧义。

## 快速开始

先到 [控制台 - API 密钥](https://sbnew.top/console/keys) 创建一个 Key（形如 `sk-zq-xxxx`），注册即有体验金：

```csharp
using Sbnew.AigcDetect;

using var client = new AigcDetectClient("sk-zq-xxxx");

// 文本检测：IsMerge = false 得到细分段（每段独立置信度）
DetectionTask task = await client.DetectTextAsync(new TextRequest("把待检测的文本粘在这里，支持中英文混排。")
{
    IsMerge = false,
});
TextResult result = task.TextResult();

Console.WriteLine($"整体 AI 置信度: {result.SoftmaxConfidence}");
Console.WriteLine($"标签占比: {string.Join(", ", result.LabelsRatio)}"); // 0=0.3, 1=0.55, 2=0.15
foreach (SegmentLabel segment in result.SegmentLabels)
{
    Console.WriteLine($"[{segment.LabelName}] {segment.Text}"); // [人工] / [AI] / [疑似AI]
}

// 图片检测：URL 或 Base64 二选一
DetectionTask imageTask = await client.DetectImageAsync(ImageRequest.FromUrl("https://example.com/a.png"));
Console.WriteLine(imageTask.ImageResult().Confidence); // AI 生成置信度

// 本地文件走 Base64
byte[] bytes = await File.ReadAllBytesAsync("local.png");
DetectionTask localTask = await client.DetectImageAsync(ImageRequest.FromBase64(Convert.ToBase64String(bytes)));
```

`DetectTextAsync` / `DetectImageAsync` 默认会**自动轮询直到出结果**，不用自己写循环。需要自行控制节奏时：

```csharp
DetectionTask task = await client.SubmitTextAsync(new TextRequest("文本")); // 只提交，立即返回
DetectionTask latest = await client.GetTaskAsync(task.TaskId);              // 幂等查询，可无限次
DetectionTask done = await client.WaitForTaskAsync(task.TaskId);            // 或交给 SDK 等到终态
```

## 返回字段怎么读

### LabelsRatio（标签占比）

三分类，键是**字符串**数字：`"0"` 人工、`"1"` AI、`"2"` 疑似 AI，值相加为 1。**实际出现哪几个键取决于本次检测命中了哪些标签**——可能只有两个键，不要写死取值逻辑，遍历即可。`result.AiRatio` 已经帮你把 `"1"` 与 `"2"` 合计好（缺失的键按 0 计）。

### SegmentLabels（分段标注）

`Position` 是 `[start, length]`：第一项是段落在全文中的起始位置（按 Unicode 字符计），**第二项是段长而不是结束下标**。已经封装成 `Start` / `Length`：

```csharp
string original = fullText.Substring(segment.Start, segment.Length);
```

### SoftmaxConfidence 与 RatioConfidence

都是整体置信度但口径不同：前者是模型对整篇的分类输出，后者与分段标签占比相关。两者明显不一致时，通常说明文本里人工与 AI 内容混杂。上游未公开这两个值的具体计算方式，请以返回值为准，不要当作精确统计公式。

## 幂等与扣费（重要）

两个提交接口**提交即扣费**（按量：文本按千字、图片按张，见[价格](https://sbnew.top/#pricing)）。SDK 的保护机制：

- 每次提交自动生成 `Idempotency-Key`，**网络超时自动重试时复用同一个 Key**，服务端会返回同一个任务，不会重复扣费
- 轮询超时抛出的 `TaskTimeoutException` 任务并没有丢——拿 `TaskId` 稍后继续 `GetTaskAsync` 即可，**不要重新提交**
- 换内容检测时让 Key 换新的（不传即自动生成）；复用旧 Key 会直接返回上一次的任务
- `Cost` 保持十进制字符串（如 `"0.0100"`），不转 `double`，避免浮点误差影响对账

## 错误处理

```csharp
try
{
    DetectionTask task = await client.DetectTextAsync("文本");
}
catch (InsufficientBalanceException e)  // 402 余额不足（未产生任务）
{
    // 去充值
}
catch (RateLimitException e)            // 429 触发限流配额
{
    // 稍后重试
}
catch (TaskFailedException e)           // 任务终态 failed（服务端按规则处理退款）
{
    Console.WriteLine($"{e.TaskId} {e.ErrorCode}"); // 如 "timeout"
}
catch (TaskTimeoutException e)          // 轮询超时（任务未丢，继续查询即可）
{
    await client.GetTaskAsync(e.TaskId);
}
catch (AigcDetectException e)           // 其余错误（400/401/403/404/5xx）
{
    Console.WriteLine($"{e.ErrorCode} {e.HttpStatus} {e.Message}");
}
```

任务失败默认抛异常；想拿到失败任务对象自己处理，用 `new TextRequest("文本") { RaiseOnFailure = false }`。

所有异常都带 `ErrorCode` / `HttpStatus`，未知错误码落回 `AigcDetectException`，信息不丢。

## API 一览

| 方法 | 对应接口 | 说明 |
|---|---|---|
| `DetectTextAsync(string)` / `DetectTextAsync(TextRequest)` | `POST /v1/text/classify` | 提交 + 自动等待 |
| `DetectImageAsync(ImageRequest)` | `POST /v1/image/classify` | 提交 + 自动等待 |
| `SubmitTextAsync` / `SubmitImageAsync` | 同上 | 只提交不等待 |
| `GetTaskAsync(taskId)` | `GET /v1/tasks/{id}` | 查询状态与结果 |
| `WaitForTaskAsync(taskId, maxPollTime, raiseOnFailure)` | — | 轮询到终态 |
| `ListUsageAsync(limit, offset)` | `GET /v1/usage` | 分页调用记录（含 total） |
| `GetPricingAsync()` | `GET /v1/pricing` | 当前计价规则 |

文本上限 20000 字符（按 Unicode 字符计）；图片需 >300×300 像素、≤10MB（jpg/png/webp）。

## 配置项

```csharp
using var client = new AigcDetectClient("sk-zq-xxxx", new AigcDetectOptions
{
    BaseUrl = "https://sbnew.top",           // 自建 / 私有部署时改这里
    Timeout = TimeSpan.FromSeconds(30),      // 单次请求超时
    PollInterval = TimeSpan.FromSeconds(2),  // 轮询间隔
    MaxPollTime = TimeSpan.FromSeconds(180), // 单次等待上限
    HttpClient = myHttpClient,               // 代理、连接池、测试桩由你接管
});
```

依赖注入里注册成单例即可（`HttpClient` 可复用）；客户端实现了 `IDisposable`，只释放自己创建的 `HttpClient`，外部传入的不动。

## 本地开发

```bash
git clone https://github.com/sjzjia/zhuque-detect-api-dotnet.git
cd zhuque-detect-api-dotnet
dotnet test      # 单元测试，用桩 HttpMessageHandler，不访问真实接口
```

## License

[MIT](LICENSE)
