using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace revit_mcp_plugin.Tools
{
    public static class ParameterParser
    {
        /// <summary>
        /// Case-insensitive property lookup on a JObject that rejects ambiguous duplicate keys
        /// (e.g. "wallType" and "WallType" both present) and invalid type conversions.
        /// </summary>
        public static bool TryGetVal<T>(JObject obj, string key, out T value, out string error)
        {
            value = default;
            error = null;

            if (obj == null || string.IsNullOrWhiteSpace(key))
                return false;

            var matches = new List<JProperty>();
            foreach (var prop in obj.Properties())
            {
                if (string.Equals(prop.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(prop);
                }
            }

            if (matches.Count == 0)
                return false;

            if (matches.Count > 1)
            {
                string names = string.Join(", ", matches.Select(m => $"'{m.Name}'"));
                error = $"Ambiguous duplicate parameter keys for '{key}': {names}.";
                return false;
            }

            JToken token = matches[0].Value;
            if (token == null || token.Type == JTokenType.Null)
                return false;

            try
            {
                value = token.ToObject<T>();
                return true;
            }
            catch (Exception ex)
            {
                error = $"Invalid value for parameter '{matches[0].Name}' (expected {typeof(T).Name}): {ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// Normalizes top-level keys of a JObject to match the canonical parameter names in the tool schema,
        /// rejecting unknown parameters and ambiguous duplicate keys.
        /// </summary>
        public static JObject NormalizeAndValidate(JObject rawArgs, RevitToolDefinition tool, out string validationError)
        {
            validationError = null;
            var normalized = new JObject();
            var input = rawArgs ?? new JObject();

            // Check for ambiguous duplicate keys (case-insensitive)
            var seenLower = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in input.Properties())
            {
                if (seenLower.TryGetValue(prop.Name, out string existingName))
                {
                    validationError = $"Ambiguous duplicate parameter keys: '{existingName}' and '{prop.Name}'.";
                    return null;
                }
                seenLower[prop.Name] = prop.Name;
            }

            // Map known parameters canonically and reject unknown parameters
            var paramByName = new Dictionary<string, RevitToolParameter>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in tool.Parameters)
            {
                paramByName[p.Name] = p;
            }

            foreach (var prop in input.Properties())
            {
                if (!paramByName.TryGetValue(prop.Name, out var paramDef))
                {
                    validationError = $"Unknown parameter '{prop.Name}' for tool '{tool.Name}'.";
                    return null;
                }

                if (!ValidateTokenType(prop.Value, paramDef.Type, paramDef.Name, out string typeErr))
                {
                    validationError = typeErr;
                    return null;
                }

                normalized[paramDef.Name] = prop.Value;
            }

            // Check required parameters
            foreach (var p in tool.Parameters)
            {
                if (p.Required && (!normalized.TryGetValue(p.Name, out JToken val) || val == null || val.Type == JTokenType.Null))
                {
                    validationError = $"Missing required parameter '{p.Name}' for tool '{tool.Name}'.";
                    return null;
                }
            }

            return normalized;
        }

        private static bool ValidateTokenType(JToken token, string expectedType, string paramName, out string error)
        {
            error = null;
            if (token == null || token.Type == JTokenType.Null)
                return true;

            switch (expectedType)
            {
                case "string":
                    if (token.Type != JTokenType.String)
                    {
                        error = $"Parameter '{paramName}' must be a string.";
                        return false;
                    }
                    return true;
                case "integer":
                    if (token.Type != JTokenType.Integer)
                    {
                        error = $"Parameter '{paramName}' must be an integer.";
                        return false;
                    }
                    return true;
                case "number":
                    if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                    {
                        error = $"Parameter '{paramName}' must be a number.";
                        return false;
                    }
                    return true;
                case "boolean":
                    if (token.Type != JTokenType.Boolean)
                    {
                        error = $"Parameter '{paramName}' must be a boolean.";
                        return false;
                    }
                    return true;
                case "array":
                    if (token.Type != JTokenType.Array)
                    {
                        error = $"Parameter '{paramName}' must be an array.";
                        return false;
                    }
                    return true;
                case "object":
                    if (token.Type != JTokenType.Object)
                    {
                        error = $"Parameter '{paramName}' must be an object.";
                        return false;
                    }
                    return true;
                default:
                    return true;
            }
        }
    }
}

