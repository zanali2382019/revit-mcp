using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] == "--help")
        {
            Console.WriteLine("Usage: RoslynDriver @response.rsp");
            return 1;
        }

        string[] lines = args[0].StartsWith("@")
            ? File.ReadAllLines(args[0].Substring(1))
            : args;

        string outPath = null;
        OutputKind kind = OutputKind.DynamicallyLinkedLibrary;
        var sources = new List<string>();
        var references = new List<string>();
        var resources = new List<ResourceDescription>();
        var defines = new List<string>();
        string assemblyName = null;

        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;

            if (line.StartsWith("-out:")) outPath = line.Substring(5).Trim('"');
            else if (line.StartsWith("-name:")) assemblyName = line.Substring(6).Trim('"');
            else if (line.StartsWith("-kind:exe")) kind = OutputKind.ConsoleApplication;
            else if (line.StartsWith("-kind:winexe")) kind = OutputKind.WindowsApplication;
            else if (line.StartsWith("-kind:dll")) kind = OutputKind.DynamicallyLinkedLibrary;
            else if (line.StartsWith("-r:")) references.Add(line.Substring(3).Trim('"'));
            else if (line.StartsWith("-d:")) defines.Add(line.Substring(3).Trim());
            else if (line.StartsWith("-res:"))
            {
                string spec = line.Substring(5);
                int comma = spec.LastIndexOf(',');
                string file = (comma > 0 ? spec.Substring(0, comma) : spec).Trim('"');
                string resName = comma > 0 ? spec.Substring(comma + 1).Trim('"') : Path.GetFileName(file);
                resources.Add(new ResourceDescription(resName, () => File.OpenRead(file), isPublic: true));
            }
            else sources.Add(line.Trim('"'));
        }

        if (string.IsNullOrEmpty(outPath))
        {
            Console.Error.WriteLine("Missing -out:<path>");
            return 1;
        }

        if (string.IsNullOrEmpty(assemblyName))
            assemblyName = Path.GetFileNameWithoutExtension(outPath);

        var parseOptions = CSharpParseOptions.Default
            .WithLanguageVersion(LanguageVersion.CSharp12)
            .WithPreprocessorSymbols(defines);

        var trees = sources.Select(s =>
            CSharpSyntaxTree.ParseText(File.ReadAllText(s, System.Text.Encoding.UTF8), parseOptions, path: s, encoding: System.Text.Encoding.UTF8)).ToList();

        var metaRefs = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string r in references)
        {
            if (File.Exists(r) && seen.Add(Path.GetFullPath(r)))
                metaRefs.Add(MetadataReference.CreateFromFile(r));
        }

        var specificDiags = new Dictionary<string, ReportDiagnostic>
        {
            { "CS1701", ReportDiagnostic.Suppress },
            { "CS1702", ReportDiagnostic.Suppress }
        };

        var compOptions = new CSharpCompilationOptions(
            kind,
            optimizationLevel: OptimizationLevel.Release,
            platform: Platform.X64,
            allowUnsafe: false,
            specificDiagnosticOptions: specificDiags);

        var compilation = CSharpCompilation.Create(
            assemblyName,
            trees,
            metaRefs,
            compOptions);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
        string pdbPath = Path.ChangeExtension(outPath, ".pdb");
        string tempOut = outPath + ".tmp";
        string tempPdb = pdbPath + ".tmp";

        bool success;
        using (var dllStream = File.Create(tempOut))
        using (var pdbStream = File.Create(tempPdb))
        {
            var result = compilation.Emit(
                dllStream,
                pdbStream,
                manifestResources: resources);

            int errors = 0;
            int warnings = 0;
            foreach (var diag in result.Diagnostics)
            {
                if (diag.Severity == DiagnosticSeverity.Error)
                {
                    errors++;
                    Console.Error.WriteLine(diag.ToString());
                }
                else if (diag.Severity == DiagnosticSeverity.Warning)
                {
                    warnings++;
                    Console.WriteLine("WARN: " + diag.ToString());
                }
            }

            success = result.Success;
            Console.WriteLine(string.Format("RoslynDriver: {0} ({1} errors, {2} warnings) -> {3}",
                success ? "SUCCESS" : "FAILED", errors, warnings, outPath));
        }

        if (success)
        {
            if (File.Exists(outPath)) File.Delete(outPath);
            if (File.Exists(pdbPath)) File.Delete(pdbPath);
            File.Move(tempOut, outPath);
            File.Move(tempPdb, pdbPath);
            return 0;
        }
        else
        {
            try { File.Delete(tempOut); } catch { }
            try { File.Delete(tempPdb); } catch { }
            return 1;
        }
    }
}
