using Autodesk.Revit.DB;

namespace revit_mcp_plugin.Tools
{
    /// <summary>
    /// Converts external AI/MCP units (millimeters, degrees) to/from Revit internal units (feet, radians).
    /// </summary>
    public static class RevitUnitConverter
    {
        public static double MmToFeet(double millimeters)
        {
            return UnitUtils.ConvertToInternalUnits(millimeters, UnitTypeId.Millimeters);
        }

        public static double FeetToMm(double feet)
        {
            return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);
        }

        public static double MetersToFeet(double meters)
        {
            return UnitUtils.ConvertToInternalUnits(meters, UnitTypeId.Meters);
        }

        public static double FeetToMeters(double feet)
        {
            return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Meters);
        }

        public static double DegreesToRadians(double degrees)
        {
            return UnitUtils.ConvertToInternalUnits(degrees, UnitTypeId.Degrees);
        }

        public static double RadiansToDegrees(double radians)
        {
            return UnitUtils.ConvertFromInternalUnits(radians, UnitTypeId.Degrees);
        }
    }
}

