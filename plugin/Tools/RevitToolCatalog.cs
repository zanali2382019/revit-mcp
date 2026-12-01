using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace revit_mcp_plugin.Tools
{
    public enum ToolSafetyLevel
    {
        Level1ReadOnly = 1,
        Level2Create = 2,
        Level3Modify = 3,
        Level4DeleteOrDynamic = 4
    }

    public sealed class RevitToolParameter
    {
        public string Name { get; set; }
        public string Type { get; set; } // string, integer, number, boolean, array, object
        public bool Required { get; set; }
        public string Description { get; set; }
        public string Units { get; set; }
        public JObject ItemsSchema { get; set; }
    }

    public sealed class RevitToolDefinition
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public ToolSafetyLevel SafetyLevel { get; set; }
        public bool RequiresTransaction { get; set; }
        public bool RequiresConfirmation => SafetyLevel >= ToolSafetyLevel.Level2Create;
        public List<RevitToolParameter> Parameters { get; set; } = new List<RevitToolParameter>();

        public JObject ToJsonSchemaObject(bool forGemini)
        {
            var props = new JObject();
            var required = new JArray();

            foreach (var p in Parameters)
            {
                string desc = string.IsNullOrEmpty(p.Units)
                    ? p.Description
                    : $"{p.Description} (Units: {p.Units})";

                var propObj = new JObject
                {
                    ["type"] = forGemini ? p.Type.ToUpperInvariant() : p.Type,
                    ["description"] = desc
                };

                if (p.Type == "array")
                {
                    propObj["items"] = p.ItemsSchema != null
                        ? (JToken)p.ItemsSchema.DeepClone()
                        : new JObject { ["type"] = forGemini ? "OBJECT" : "object" };
                }

                props[p.Name] = propObj;
                if (p.Required) required.Add(p.Name);
            }

            var root = new JObject
            {
                ["type"] = forGemini ? "OBJECT" : "object",
                ["properties"] = props
            };

            if (required.Count > 0)
            {
                root["required"] = required;
            }

            return root;
        }
    }

    public static class RevitToolCatalog
    {
        public const string SystemPrompt =
            "You are ITQAN Revit AI Assistant, an expert Autodesk Revit BIM engineer embedded directly inside Revit. " +
            "Use the provided Revit tools to inspect the active model, query elements, and perform requested modeling operations safely. " +
            "All linear dimensions and coordinates in RevitMCPCommandSet tools use millimeters (mm) unless explicitly noted otherwise. " +
            "Never invent ElementIds or family type IDs: query the model first using get_available_family_types, get_current_view_info, or get_current_view_elements. " +
            "Respond concisely in the user's language (Arabic or English).";

        private static readonly List<RevitToolDefinition> _tools = BuildCatalog();
        private static readonly Dictionary<string, RevitToolDefinition> _byName =
            _tools.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);

        public static IReadOnlyList<RevitToolDefinition> All => _tools;

        public static bool TryGet(string name, out RevitToolDefinition tool)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                tool = null;
                return false;
            }
            return _byName.TryGetValue(name.Trim(), out tool);
        }

        public static JArray GetGeminiFunctionDeclarations()
        {
            var arr = new JArray();
            foreach (var t in _tools)
            {
                arr.Add(new JObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = t.ToJsonSchemaObject(forGemini: true)
                });
            }
            return arr;
        }

        public static JArray GetOpenAiTools()
        {
            var arr = new JArray();
            foreach (var t in _tools)
            {
                arr.Add(new JObject
                {
                    ["type"] = "function",
                    ["function"] = new JObject
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description,
                        ["parameters"] = t.ToJsonSchemaObject(forGemini: false)
                    }
                });
            }
            return arr;
        }

        private static List<RevitToolDefinition> BuildCatalog()
        {
            return new List<RevitToolDefinition>
            {
                // Level 1: Read-only
                new RevitToolDefinition
                {
                    Name = "say_hello",
                    Description = "Displays a greeting dialog in Revit to verify connectivity.",
                    SafetyLevel = ToolSafetyLevel.Level1ReadOnly,
                    RequiresTransaction = false,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "message", Type = "string", Required = false, Description = "Optional greeting message." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "get_current_view_info",
                    Description = "Get metadata about the currently active Revit view (name, type, scale, level, ID).",
                    SafetyLevel = ToolSafetyLevel.Level1ReadOnly,
                    RequiresTransaction = false
                },
                new RevitToolDefinition
                {
                    Name = "get_current_view_elements",
                    Description = "Get elements visible in the current Revit view, optionally filtered by categories.",
                    SafetyLevel = ToolSafetyLevel.Level1ReadOnly,
                    RequiresTransaction = false,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "modelCategoryList", Type = "array", Required = false, Description = "List of model built-in category names (e.g. OST_Walls).", ItemsSchema = new JObject { ["type"] = "string" } },
                        new RevitToolParameter { Name = "annotationCategoryList", Type = "array", Required = false, Description = "List of annotation category names.", ItemsSchema = new JObject { ["type"] = "string" } },
                        new RevitToolParameter { Name = "includeHidden", Type = "boolean", Required = false, Description = "Include hidden elements." },
                        new RevitToolParameter { Name = "limit", Type = "integer", Required = false, Description = "Maximum number of elements to return." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "get_selected_elements",
                    Description = "Get details of elements currently selected in the Revit UI.",
                    SafetyLevel = ToolSafetyLevel.Level1ReadOnly,
                    RequiresTransaction = false,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "limit", Type = "integer", Required = false, Description = "Maximum elements to return." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "get_available_family_types",
                    Description = "Query available family types in the active Revit document, optionally filtered by category.",
                    SafetyLevel = ToolSafetyLevel.Level1ReadOnly,
                    RequiresTransaction = false,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "categoryList", Type = "array", Required = false, Description = "Built-in category names (e.g. OST_Walls, OST_Doors).", ItemsSchema = new JObject { ["type"] = "string" } },
                        new RevitToolParameter { Name = "familyNameFilter", Type = "string", Required = false, Description = "Optional family name filter." },
                        new RevitToolParameter { Name = "limit", Type = "integer", Required = false, Description = "Maximum types to return." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "ai_element_filter",
                    Description = "Filter Revit elements by category, type, level, or bounding box.",
                    SafetyLevel = ToolSafetyLevel.Level1ReadOnly,
                    RequiresTransaction = false,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "data", Type = "object", Required = true, Description = "Filter criteria object." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "export_room_data",
                    Description = "Extract all rooms with area, volume, perimeter, and parameters.",
                    SafetyLevel = ToolSafetyLevel.Level1ReadOnly,
                    RequiresTransaction = false,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "includeUnplaced", Type = "boolean", Required = false, Description = "Include unplaced rooms." },
                        new RevitToolParameter { Name = "includeParameters", Type = "boolean", Required = false, Description = "Include custom parameters." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "get_material_quantities",
                    Description = "Calculate material quantities and takeoffs (area, volume) across the model.",
                    SafetyLevel = ToolSafetyLevel.Level1ReadOnly,
                    RequiresTransaction = false,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "categoryFilter", Type = "array", Required = false, Description = "Optional category filter list.", ItemsSchema = new JObject { ["type"] = "string" } },
                        new RevitToolParameter { Name = "selectedElementsOnly", Type = "boolean", Required = false, Description = "Only inspect selected elements." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "analyze_model_statistics",
                    Description = "Analyze model statistics: element counts by category, family, type, and level.",
                    SafetyLevel = ToolSafetyLevel.Level1ReadOnly,
                    RequiresTransaction = false,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "includeTypes", Type = "boolean", Required = false, Description = "Include type breakdown." },
                        new RevitToolParameter { Name = "includeLevels", Type = "boolean", Required = false, Description = "Include level breakdown." }
                    }
                },

                // Level 2: Create
                new RevitToolDefinition
                {
                    Name = "create_line_based_element",
                    Description = "Create line-based elements (walls, beams, pipes). All coordinates and dimensions are in millimeters (mm).",
                    SafetyLevel = ToolSafetyLevel.Level2Create,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "data", Type = "array", Required = true, Units = "mm", Description = "Array of line elements with category, typeId, locationLine {p0,p1}, thickness, height, baseLevel, baseOffset." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "create_point_based_element",
                    Description = "Create point-based family instances (doors, windows, columns, furniture). Coordinates in mm.",
                    SafetyLevel = ToolSafetyLevel.Level2Create,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "data", Type = "array", Required = true, Units = "mm", Description = "Array of point-based elements with category, typeId, locationPoint {x,y,z}, width, depth, height, baseLevel, baseOffset." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "create_surface_based_element",
                    Description = "Create surface-based elements (floors, roofs, ceilings). Coordinates and thickness in mm.",
                    SafetyLevel = ToolSafetyLevel.Level2Create,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "data", Type = "array", Required = true, Units = "mm", Description = "Array of surface elements with category, typeId, boundary, thickness, baseLevel, baseOffset." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "create_level",
                    Description = "Create levels at specified elevations (mm) with automatic floor plan views.",
                    SafetyLevel = ToolSafetyLevel.Level2Create,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "elevation", Type = "number", Required = true, Units = "mm", Description = "Level elevation." },
                        new RevitToolParameter { Name = "name", Type = "string", Required = false, Description = "Optional level name." },
                        new RevitToolParameter { Name = "createPlanView", Type = "boolean", Required = false, Description = "Create floor plan view." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "create_grid",
                    Description = "Create orthogonal grid systems with spacing in mm.",
                    SafetyLevel = ToolSafetyLevel.Level2Create,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "xCount", Type = "integer", Required = false, Description = "Number of X grids." },
                        new RevitToolParameter { Name = "yCount", Type = "integer", Required = false, Description = "Number of Y grids." },
                        new RevitToolParameter { Name = "xSpacing", Type = "number", Required = false, Units = "mm", Description = "Spacing between X grids." },
                        new RevitToolParameter { Name = "ySpacing", Type = "number", Required = false, Units = "mm", Description = "Spacing between Y grids." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "create_structural_framing_system",
                    Description = "Create a structural beam framing system with spacing in mm.",
                    SafetyLevel = ToolSafetyLevel.Level2Create,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "levelId", Type = "integer", Required = false, Description = "Target level ID." },
                        new RevitToolParameter { Name = "spacing", Type = "number", Required = false, Units = "mm", Description = "Beam spacing." },
                        new RevitToolParameter { Name = "boundary", Type = "array", Required = false, Units = "mm", Description = "Boundary points." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "create_room",
                    Description = "Create and place a room at specified coordinates (mm) on a level.",
                    SafetyLevel = ToolSafetyLevel.Level2Create,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "x", Type = "number", Required = true, Units = "mm", Description = "X coordinate." },
                        new RevitToolParameter { Name = "y", Type = "number", Required = true, Units = "mm", Description = "Y coordinate." },
                        new RevitToolParameter { Name = "levelId", Type = "integer", Required = false, Description = "Level ElementId." },
                        new RevitToolParameter { Name = "name", Type = "string", Required = false, Description = "Room name." },
                        new RevitToolParameter { Name = "number", Type = "string", Required = false, Description = "Room number." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "create_dimensions",
                    Description = "Create dimension annotations between elements or points in the current view.",
                    SafetyLevel = ToolSafetyLevel.Level2Create,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "elementIds", Type = "array", Required = false, Description = "Element IDs to dimension.", ItemsSchema = new JObject { ["type"] = "string" } },
                        new RevitToolParameter { Name = "dimensionType", Type = "string", Required = false, Description = "Dimension style/type." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "tag_walls",
                    Description = "Tag all walls in the current view.",
                    SafetyLevel = ToolSafetyLevel.Level2Create,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "useLeader", Type = "boolean", Required = false, Description = "Whether to include leaders." },
                        new RevitToolParameter { Name = "tagTypeId", Type = "string", Required = false, Description = "Optional tag type ElementId." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "tag_rooms",
                    Description = "Tag all rooms in the current view.",
                    SafetyLevel = ToolSafetyLevel.Level2Create,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "useLeader", Type = "boolean", Required = false, Description = "Whether to include leaders." },
                        new RevitToolParameter { Name = "tagTypeId", Type = "string", Required = false, Description = "Optional tag type ElementId." }
                    }
                },

                // Level 3: Modify
                new RevitToolDefinition
                {
                    Name = "color_splash",
                    Description = "Color elements in the current view by category and parameter value.",
                    SafetyLevel = ToolSafetyLevel.Level3Modify,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "categoryName", Type = "string", Required = true, Description = "Target category name." },
                        new RevitToolParameter { Name = "parameterName", Type = "string", Required = true, Description = "Parameter name to group colors by." },
                        new RevitToolParameter { Name = "useGradient", Type = "boolean", Required = false, Description = "Use gradient palette." }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "operate_element",
                    Description = "Operate on elements (Select, Hide, Isolate, Unhide, ResetVisibility, SetColor).",
                    SafetyLevel = ToolSafetyLevel.Level3Modify,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "data", Type = "object", Required = true, Description = "Operation payload including elementIds and action." }
                    }
                },

                // Level 4: Delete / Dynamic
                new RevitToolDefinition
                {
                    Name = "delete_element",
                    Description = "Delete one or more elements from the Revit model by ElementId.",
                    SafetyLevel = ToolSafetyLevel.Level4DeleteOrDynamic,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "elementIds", Type = "array", Required = true, Description = "Array of ElementId strings to delete.", ItemsSchema = new JObject { ["type"] = "string" } }
                    }
                },
                new RevitToolDefinition
                {
                    Name = "send_code_to_revit",
                    Description = "Execute dynamic C# code in Revit with access to Document and Revit API.",
                    SafetyLevel = ToolSafetyLevel.Level4DeleteOrDynamic,
                    RequiresTransaction = true,
                    Parameters = new List<RevitToolParameter>
                    {
                        new RevitToolParameter { Name = "code", Type = "string", Required = true, Description = "C# code snippet to execute." },
                        new RevitToolParameter { Name = "parameters", Type = "array", Required = false, Description = "Optional parameters." }
                    }
                }
            };
        }
    }
}

