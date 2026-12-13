using System;

namespace Sbnew.AigcDetect
{
    /// <summary>
    /// 所有 SDK 异常的父类。
    ///
    /// 错误码取值与服务端一一对应：
    /// invalid_param / missing_idempotency_key   400 ValidationException
    /// invalid_api_key                            401 AuthenticationException
    /// insufficient_balance                       402 InsufficientBalanceException
    /// provider_disabled                          403 ProviderDisabledException
    /// not_found                                  404 NotFoundException
    /// quota_exceeded                             429 RateLimitException
    /// timeout / internal_error / 5xx             ServerException
    ///
    /// 不认识的错误码落回本类，ErrorCode / HttpStatus 仍然保留。
    /// </summary>
    public class AigcDetectException : Exception
    {
        public AigcDetectException(string message, string errorCode = "", int httpStatus = 0)
            : base(message)
        {
            ErrorCode = errorCode ?? string.Empty;
            HttpStatus = httpStatus;
        }

        public AigcDetectException(string message, Exception? innerException, string errorCode = "", int httpStatus = 0)
            : base(message, innerException)
        {
            ErrorCode = errorCode ?? string.Empty;
            HttpStatus = httpStatus;
        }

        /// <summary>业务错误码，如 "insufficient_balance"；网络层错误为空字符串。</summary>
        public string ErrorCode { get; }

        /// <summary>HTTP 状态码，网络层错误为 0。</summary>
        public int HttpStatus { get; }
    }

    /// <summary>请求参数不合法（400），含缺少 Idempotency-Key 的情况。</summary>
    public sealed class ValidationException : AigcDetectException
    {
        public ValidationException(string message, string errorCode, int httpStatus)
            : base(message, errorCode, httpStatus)
        {
        }
    }

    /// <summary>API Key 无效（401）。</summary>
    public sealed class AuthenticationException : AigcDetectException
    {
        public AuthenticationException(string message, string errorCode, int httpStatus)
            : base(message, errorCode, httpStatus)
        {
        }
    }

    /// <summary>账户余额不足（402），提交即扣费因此请求被拒绝，未产生任务。</summary>
    public sealed class InsufficientBalanceException : AigcDetectException
    {
        public InsufficientBalanceException(string message, string errorCode, int httpStatus)
            : base(message, errorCode, httpStatus)
        {
        }
    }

    /// <summary>该检测能力当前停用（403）。</summary>
    public sealed class ProviderDisabledException : AigcDetectException
    {
        public ProviderDisabledException(string message, string errorCode, int httpStatus)
            : base(message, errorCode, httpStatus)
        {
        }
    }

    /// <summary>taskId 不存在或不属于当前 Key（404）。</summary>
    public sealed class NotFoundException : AigcDetectException
    {
        public NotFoundException(string message, string errorCode, int httpStatus)
            : base(message, errorCode, httpStatus)
        {
        }
    }

    /// <summary>触发限流配额（429）。</summary>
    public sealed class RateLimitException : AigcDetectException
    {
        public RateLimitException(string message, string errorCode, int httpStatus)
            : base(message, errorCode, httpStatus)
        {
        }
    }

    /// <summary>服务端错误（5xx），含 timeout / internal_error。</summary>
    public sealed class ServerException : AigcDetectException
    {
        public ServerException(string message, string errorCode, int httpStatus)
            : base(message, errorCode, httpStatus)
        {
        }
    }

    /// <summary>
    /// 任务进入 failed 终态。
    ///
    /// 与"请求失败"不同：请求本身是成功的，任务也在服务端落了终态。
    /// 是否退款由服务端策略决定，客户端不需要也无法干预。
    /// </summary>
    public sealed class TaskFailedException : AigcDetectException
    {
        public TaskFailedException(string message, string errorCode, string taskId)
            : base(message, errorCode, 0)
        {
            TaskId = taskId ?? string.Empty;
        }

        /// <summary>失败的任务 ID。</summary>
        public string TaskId { get; }
    }

    /// <summary>
    /// 轮询超时：超过等待上限任务仍未到终态。
    ///
    /// 任务还在服务端继续执行，不会丢失。拿到 TaskId 后随时可以
    /// GetTaskAsync(taskId) 继续查，不要重新提交——那会再扣一次费。
    /// </summary>
    public sealed class TaskTimeoutException : AigcDetectException
    {
        public TaskTimeoutException(string taskId, TimeSpan elapsed)
            : base($"任务 {taskId} 轮询 {elapsed.TotalSeconds:F0}s 未到终态，可稍后用 GetTaskAsync() 继续查询，请勿重新提交")
        {
            TaskId = taskId ?? string.Empty;
            Elapsed = elapsed;
        }

        /// <summary>超时的任务 ID。</summary>
        public string TaskId { get; }

        /// <summary>已经等待的时长。</summary>
        public TimeSpan Elapsed { get; }
    }

    /// <summary>
    /// 网络层错误（超时 / 连接失败），SDK 内部用于判定"提交是否值得重试"。
    /// 只有这类错误可以安全重试，使用方仍可按 AigcDetectException 统一捕获。
    /// </summary>
    internal sealed class NetworkException : AigcDetectException
    {
        internal NetworkException(string message, Exception? innerException = null)
            : base(message, innerException)
        {
        }
    }

    /// <summary>把 HTTP 状态码 + 业务错误码映射成具体异常；未知组合落回父类。</summary>
    internal static class ErrorMapper
    {
        internal static AigcDetectException FromHttp(int status, string errorCode, string message)
        {
            string safeMessage = string.IsNullOrEmpty(message) ? "请求失败" : message;

            if (status >= 500)
            {
                return new ServerException(safeMessage, errorCode, status);
            }

            switch (status)
            {
                case 400:
                    return new ValidationException(safeMessage, errorCode, status);
                case 401:
                    return new AuthenticationException(safeMessage, errorCode, status);
                case 402:
                    return new InsufficientBalanceException(safeMessage, errorCode, status);
                case 403:
                    return new ProviderDisabledException(safeMessage, errorCode, status);
                case 404:
                    return new NotFoundException(safeMessage, errorCode, status);
                case 429:
                    return new RateLimitException(safeMessage, errorCode, status);
                default:
                    return new AigcDetectException(safeMessage, errorCode, status);
            }
        }
    }
}
