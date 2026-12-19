using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scorpio.Auditing
{
    /// <summary>
    /// 基于 System.Text.Json 的默认序列化器，使用固定的 camelCase、忽略 null 和有界深度选项。
    /// </summary>
    public sealed class JsonAuditSerializer : IAuditSerializer
    {
        internal static readonly JsonSerializerOptions SerializerOptions = CreateOptions();

        /// <inheritdoc />
        public string Serialize(object value)
        {
            return JsonSerializer.Serialize(value, value?.GetType() ?? typeof(object), SerializerOptions);
        }

        private static JsonSerializerOptions CreateOptions()
        {
            return new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                WriteIndented = false,
                MaxDepth = 64,
            };
        }
    }
}
