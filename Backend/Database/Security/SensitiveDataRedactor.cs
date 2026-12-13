using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace JeevikaERP.Database.Security
{
    /// <summary>
    /// Redacts passwords, tokens, keys, and connection secrets before writing to logs or audit trails.
    /// </summary>
    public static class SensitiveDataRedactor
    {
        private static readonly HashSet<string> SensitiveKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "password", "passwordhash", "passphrase", "secret", "secretkey",
            "token", "jwttoken", "accesstoken", "refreshtoken", "authorization",
            "encryptionkey", "recoverykey", "apikey", "connectionstring", "pgpassword"
        };

        private static readonly Regex JsonSecretRegex = new(
            @"(?i)(""(?:password|passwordhash|passphrase|secret|secretkey|token|jwttoken|accesstoken|refreshtoken|authorization|encryptionkey|recoverykey|apikey|connectionstring|pgpassword)""\s*:\s*"")([^""]+)("")",
            RegexOptions.Compiled);

        private static readonly Regex KeyValueSecretRegex = new(
            @"(?i)(password|passphrase|secret|token|encryptionkey|recoverykey|apikey)\s*([:=])\s*([^\s,;""'}]+)",
            RegexOptions.Compiled);

        public static string RedactText(string? input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            var step1 = JsonSecretRegex.Replace(input, "$1[REDACTED]$3");
            return KeyValueSecretRegex.Replace(step1, "$1$2[REDACTED]");
        }

        public static Dictionary<string, object?> RedactDictionary(IDictionary<string, object?>? source)
        {
            var clean = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            if (source == null) return clean;

            foreach (var kvp in source)
            {
                if (SensitiveKeys.Contains(kvp.Key))
                {
                    clean[kvp.Key] = "[REDACTED]";
                }
                else if (kvp.Value is IDictionary<string, object?> nested)
                {
                    clean[kvp.Key] = RedactDictionary(nested);
                }
                else if (kvp.Value is string s)
                {
                    clean[kvp.Key] = RedactText(s);
                }
                else
                {
                    clean[kvp.Key] = kvp.Value;
                }
            }
            return clean;
        }
    }
}
