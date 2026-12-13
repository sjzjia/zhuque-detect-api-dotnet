using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Sbnew.AigcDetect
{
    /// <summary>
    /// JSON → 模型的映射。全部集中在这里，字段名的 snake_case 与 camelCase
    /// 转换只发生一次，其他位置不要二次映射。
    /// </summary>
    internal static class JsonMapping
    {
        internal static DetectionTask ToTask(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return new DetectionTask(string.Empty, string.Empty, string.Empty, string.Empty, null, null, null, null, null, null);
            }

            JsonElement? result = null;
            if (element.TryGetProperty("result", out JsonElement rawResult)
                && rawResult.ValueKind != JsonValueKind.Null
                && rawResult.ValueKind != JsonValueKind.Undefined)
            {
                result = rawResult.Clone();
            }

            return new DetectionTask(
                ReadString(element, "task_id") ?? string.Empty,
                ReadString(element, "provider") ?? string.Empty,
                ReadString(element, "status") ?? string.Empty,
                ReadString(element, "cost") ?? string.Empty,
                result,
                ReadString(element, "error_code"),
                ReadString(element, "error_msg"),
                ReadLong(element, "latency_ms"),
                ReadString(element, "created_at"),
                ReadString(element, "finished_at"));
        }

        internal static TextResult ParseTextResult(JsonElement element)
        {
            var ratios = new Dictionary<string, double>(StringComparer.Ordinal);
            if (element.TryGetProperty("labels_ratio", out JsonElement labelRatio)
                && labelRatio.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in labelRatio.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Number)
                    {
                        ratios[property.Name] = property.Value.GetDouble();
                    }
                }
            }

            var segments = new List<SegmentLabel>();
            if (element.TryGetProperty("segment_labels", out JsonElement segmentLabels)
                && segmentLabels.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in segmentLabels.EnumerateArray())
                {
                    var position = new List<int>();
                    if (item.TryGetProperty("position", out JsonElement rawPosition)
                        && rawPosition.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement number in rawPosition.EnumerateArray())
                        {
                            if (number.ValueKind == JsonValueKind.Number)
                            {
                                position.Add(number.GetInt32());
                            }
                        }
                    }

                    segments.Add(new SegmentLabel(
                        ReadString(item, "text") ?? string.Empty,
                        ReadInt(item, "label", -1),
                        ReadDouble(item, "conf", 0d),
                        ReadInt(item, "order", 0),
                        position));
                }
            }

            return new TextResult(
                ReadString(element, "status") ?? string.Empty,
                ReadDouble(element, "softmax_confidence", 0d),
                ReadDouble(element, "ratio_confidence", 0d),
                ratios,
                segments,
                ReadString(element, "msg"));
        }

        internal static ImageResult ParseImageResult(JsonElement element)
        {
            double confidence = 0d;
            if (element.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Object)
            {
                confidence = ReadDouble(data, "confidence", 0d);
            }

            return new ImageResult(
                ReadString(element, "status") ?? string.Empty,
                confidence,
                ReadString(element, "message"));
        }

        internal static PricingRule ToPricingRule(JsonElement element)
        {
            return new PricingRule(
                ReadString(element, "provider") ?? string.Empty,
                ReadString(element, "charge_mode") ?? string.Empty,
                ReadInt(element, "unit_size", 0),
                ReadString(element, "unit_price") ?? string.Empty,
                ReadString(element, "min_charge") ?? string.Empty,
                ReadInt(element, "enabled", 0),
                ReadString(element, "updated_at"));
        }

        internal static UsagePage ToUsagePage(JsonElement element)
        {
            var tasks = new List<DetectionTask>();
            if (element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty("list", out JsonElement list)
                && list.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in list.EnumerateArray())
                {
                    tasks.Add(ToTask(item));
                }
            }

            return new UsagePage(
                tasks,
                ReadInt(element, "total", 0),
                ReadInt(element, "limit", 0),
                ReadInt(element, "offset", 0));
        }

        internal static string? ReadString(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value))
            {
                return null;
            }

            switch (value.ValueKind)
            {
                case JsonValueKind.String:
                    return value.GetString();
                case JsonValueKind.Number:
                    return value.GetRawText();
                case JsonValueKind.True:
                    return "true";
                case JsonValueKind.False:
                    return "false";
                default:
                    return null;
            }
        }

        internal static double ReadDouble(JsonElement element, string name, double fallback)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value))
            {
                return fallback;
            }

            if (value.ValueKind == JsonValueKind.Number)
            {
                return value.GetDouble();
            }

            if (value.ValueKind == JsonValueKind.String
                && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            {
                return parsed;
            }

            return fallback;
        }

        internal static int ReadInt(JsonElement element, string name, int fallback)
        {
            long? value = ReadLong(element, name);
            return value.HasValue ? (int)value.Value : fallback;
        }

        internal static long? ReadLong(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value))
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long parsed))
            {
                return parsed;
            }

            if (value.ValueKind == JsonValueKind.String
                && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long fromString))
            {
                return fromString;
            }

            return null;
        }
    }
}
