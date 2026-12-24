using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// Run from the MCP repository root. This inventory is intentionally independent of the
// command decision table. An interface name in a source file does not prove runtime coverage.
if (args.Length is not (1 or 2) || !File.Exists("Editors.AssetEditorMCP/EditorTools.cs"))
    throw new ArgumentException("Run at the MCP root and specify an output CSV plus an optional MCP ZIP.");
var compiler = new CSharpParseOptions(LanguageVersion.Preview,preprocessorSymbols:["WINDOWS","NET10_0"]);
var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
foreach (var arg in new[]{"-C","TheAssetEditor","ls-files","-z","--","AssetEditor","AssetEditor.Hosting","Shared","Editors","GameWorld","AssetEditorUpdater"})
    start.ArgumentList.Add(arg);
using var git = Process.Start(start)!;
var paths = git.StandardOutput.ReadToEnd().Split('\0',StringSplitOptions.RemoveEmptyEntries);
git.WaitForExit();
if (git.ExitCode != 0 || paths.Length == 0) throw new IOException("Missing AE checkout.");
var mcp = Directory.EnumerateFiles("Editors.AssetEditorMCP","*.cs")
    .SelectMany(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path),compiler).GetRoot().DescendantTokens()
        .Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => (t.ValueText,path)))
    .ToLookup(t => t.ValueText,t => Path.GetFileName(t.path));
// Inspect the package without executing it. MemberRef contains statically referenced names.
// A reference may use one of several overloads, or exist only on a guard/preview path.
// Dynamic calls, implementations, generic type specifications and host-internal calls are not counted.
var links = new HashSet<(string Type,string Name)>();
if (args.Length == 2)
{
    using var archive = ZipFile.OpenRead(args[1]);
    var dll = archive.GetEntry("Editors.AssetEditorMCP.dll") ?? throw new InvalidDataException("No plugin DLL");
    using var stream = new MemoryStream();
    using (var source = dll.Open()) source.CopyTo(stream);
    stream.Position = 0;
    using var pe = new PEReader(stream);
    var md = pe.GetMetadataReader();
    foreach (var handle in md.MemberReferences)
    {
        var member = md.GetMemberReference(handle);
        if (member.Parent.Kind != HandleKind.TypeReference) continue;
        var type = md.GetTypeReference((TypeReferenceHandle)member.Parent);
        links.Add((md.GetString(type.Namespace)+"."+md.GetString(type.Name),md.GetString(member.Name)));
    }
    if (links.Count == 0) throw new InvalidDataException("Empty member reference list");
}
static string Quote(string text) => "\"" + text.Replace("\"","\"\"") + "\"";
using var output = new StreamWriter(new FileStream(args[0],FileMode.CreateNew),new UTF8Encoding(true));
output.WriteLine("接口,成员类型,声明,来源,行号,MCP 中出现接口名的文件（仅供定位）,插件 DLL 同接口同名引用（不区分重载）");
var files=0;
var interfaces=0;
var members=0;
foreach (var path in paths.Where(p => p.EndsWith(".cs") && !p.Contains("Test")).Order(StringComparer.Ordinal))
{
    files++;
    var root = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine("TheAssetEditor",path)),compiler).GetRoot();
    foreach (var api in root.DescendantNodes().OfType<InterfaceDeclarationSyntax>().Where(i => i.Modifiers.Any(SyntaxKind.PublicKeyword)))
    {
        interfaces++;
        var name = api.Identifier.ValueText;
        var ns = string.Join(".",api.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString()));
        var references = string.Join(" ",mcp[name].Distinct().Order(StringComparer.Ordinal));
        void Row(SyntaxNode node,string kind,string signature)
        {
            var line = node.GetLocation().GetLineSpan().StartLinePosition.Line+1;
            var candidates = node switch
            {
                MethodDeclarationSyntax m => new[]{m.Identifier.ValueText},
                PropertyDeclarationSyntax p => new[]{"get_"+p.Identifier.ValueText,"set_"+p.Identifier.ValueText},
                EventFieldDeclarationSyntax e => e.Declaration.Variables.SelectMany(x =>
                    new[]{"add_"+x.Identifier.ValueText,"remove_"+x.Identifier.ValueText}).ToArray(),
                _ => Array.Empty<string>()
            };
            var matches = candidates.Where(id => links.Contains((ns+"."+name,id))).ToArray();
            var evidence = kind == "接口" ? "" : args.Length == 1 ? "未读包" :
                matches.Length == 0 ? "未见静态同名引用" : string.Join(" ",matches);
            output.WriteLine(string.Join(",",new[]{ns+"."+name,kind,signature,path,line.ToString(),references,evidence}.Select(Quote)));
        }
        Row(api,"接口",name+api.TypeParameterList?.ToString()+api.BaseList?.ToString());
        foreach (var member in api.Members.Where(m=>!m.Modifiers.Any(SyntaxKind.PrivateKeyword)))
        {
            members++;
            var signature = member switch
            {
                MethodDeclarationSyntax m => $"{m.ReturnType} {m.Identifier}{m.TypeParameterList}{m.ParameterList.NormalizeWhitespace()}",
                PropertyDeclarationSyntax p => $"{p.Type} {p.Identifier} {string.Join(" ",p.AccessorList?.Accessors.Select(a=>a.Keyword.Text) ?? [])}",
                _ => member.WithoutTrivia().NormalizeWhitespace().ToString()
            };
            Row(member,member.Kind().ToString(),signature.ReplaceLineEndings(" "));
        }
    }
}
Console.WriteLine($"{files} files, {interfaces} public interface declarations, {members} declared members.");
