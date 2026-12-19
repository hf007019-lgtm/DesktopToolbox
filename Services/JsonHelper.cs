using System;
using System.Text;
using System.Web.Script.Serialization;

namespace DesktopToolbox.Services
{
    /// <summary>
    /// 基于 .NET 内置 JavaScriptSerializer 的可读格式化 JSON 序列化辅助类
    /// </summary>
    public static class JsonHelper
    {
        private static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = int.MaxValue;
            return serializer;
        }

        public static string Serialize(object obj, bool prettyPrint)
        {
            JavaScriptSerializer serializer = CreateSerializer();
            string raw = serializer.Serialize(obj);
            return prettyPrint ? FormatJson(raw) : raw;
        }

        public static T Deserialize<T>(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return default(T);
            }
            JavaScriptSerializer serializer = CreateSerializer();
            return serializer.Deserialize<T>(json);
        }

        /// <summary>
        /// 将紧凑 JSON 格式化为缩进可读形式
        /// </summary>
        public static string FormatJson(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return string.Empty;
            }

            StringBuilder sb = new StringBuilder(json.Length * 2);
            bool inQuotes = false;
            int indent = 0;

            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];

                if (ch == '"' && !IsEscaped(json, i))
                {
                    inQuotes = !inQuotes;
                    sb.Append(ch);
                    continue;
                }

                if (inQuotes)
                {
                    sb.Append(ch);
                    continue;
                }

                if (char.IsWhiteSpace(ch))
                {
                    continue;
                }

                switch (ch)
                {
                    case '{':
                    case '[':
                        sb.Append(ch);
                        if (i + 1 < json.Length && ((ch == '{' && json[i + 1] == '}') || (ch == '[' && json[i + 1] == ']')))
                        {
                            sb.Append(json[i + 1]);
                            i++;
                        }
                        else
                        {
                            indent++;
                            sb.AppendLine();
                            AppendIndent(sb, indent);
                        }
                        break;

                    case '}':
                    case ']':
                        indent = Math.Max(0, indent - 1);
                        sb.AppendLine();
                        AppendIndent(sb, indent);
                        sb.Append(ch);
                        break;

                    case ',':
                        sb.Append(ch);
                        sb.AppendLine();
                        AppendIndent(sb, indent);
                        break;

                    case ':':
                        sb.Append(": ");
                        break;

                    default:
                        sb.Append(ch);
                        break;
                }
            }

            return sb.ToString();
        }

        private static bool IsEscaped(string str, int index)
        {
            int backslashCount = 0;
            int pos = index - 1;
            while (pos >= 0 && str[pos] == '\\')
            {
                backslashCount++;
                pos--;
            }
            return (backslashCount % 2) == 1;
        }

        private static void AppendIndent(StringBuilder sb, int indent)
        {
            for (int i = 0; i < indent; i++)
            {
                sb.Append("  ");
            }
        }
    }
}
