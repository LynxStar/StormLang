from pathlib import Path
import shutil
import subprocess
import sys

root = Path(__file__).resolve().parents[4]
scratch = root / '.carbonek/resolution-reference'
scratch.mkdir(parents=True, exist_ok=True)
reference = Path(__file__).resolve().parent
suites = ['StormImportResolverTests', 'NamespacedImportTests', 'ValidationPassTests', 'NullableLeftRecursionTests', 'InlineBlockReachabilityTests', 'InlinePrefixVerificationTests', 'ModeValidationPassTests', 'TraitValidationPassTests', 'StormTraitStructuralSatisfactionPropertyTests', 'AlternativeShadowingTests', 'NestedInlineTraitPropagationTests', 'ResolutionNamingTests']
for folder in ['Frontend', 'Resolve', 'Validate', 'Diagnostics', 'IR', 'Emit', 'Analyze']:
    target = scratch / folder
    target.mkdir(exist_ok=True)
    for source in (root / folder).glob('*.cs'):
        content = source.read_text(encoding='utf-8-sig')
        content = content.replace('bool Equals(object x, object y)', 'bool Equals(object? x, object? y)')
        if source.stem in ['NameResolutionPass', 'ModeValidationPass', 'ReachabilityPass', 'TraitValidationPass', 'InlinePrefixVerification']:
            method = 'Verify' if source.stem == 'InlinePrefixVerification' else 'Run'
            signature = f'public static List<StormDiagnostic> {method}(StormGrammar grammar)'
            content = content.replace(signature, f'''public static List<StormDiagnostic> {method}(StormGrammar grammar)
    {{
        var result = {method}Core(grammar);
        Capture.Validation("{source.stem}", grammar, result);
        return result;
    }}

    private static List<StormDiagnostic> {method}Core(StormGrammar grammar)''')
        if source.stem == 'LeftRecursionPass':
            content = content.replace('return search.Diagnostics;', 'Capture.Left(declarations, lookup, search.Diagnostics);\n        return search.Diagnostics;')
        if source.stem == 'StormGrammar':
            content = content.replace('return new StormGrammar(', 'var result = new StormGrammar(')
            content = content.replace('            modeNames);', '            modeNames);\n        Capture.Resolution(resolution, result);\n        return result;')
        if source.stem == 'StormImportResolver':
            content = content.replace('private bool failed;', 'private bool failed;\n    private Dictionary<string, string?> captured = new(StringComparer.OrdinalIgnoreCase);')
            content = content.replace('var contents = readFile(canonicalPath);', 'var contents = readFile(canonicalPath);\n        captured[canonicalPath] = contents;')
            content = content.replace('return new ImportResolutionResult(', 'var result = new ImportResolutionResult(')
            content = content.replace('            !failed);', '            !failed);\n        Capture.Import(result, captured);\n        return result;')
        (target / source.name).write_text(content)
for suite in suites + ['InlineBlockTestGrammar']:
    shutil.copyfile(root / f'Test/Storm.SourceGenerator.Tests/{suite}.cs', scratch / f'{suite}.cs')
for source in reference.glob('*.cs'):
    shutil.copyfile(source, scratch / source.name)
shutil.copyfile(root / 'Test/Fixtures/Frontend/Reference/FrontendSnapshot.cs', scratch / 'FrontendSnapshot.cs')
(scratch / 'Reference.csproj').write_text('''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><LangVersion>latest</LangVersion><EnableNETAnalyzers>false</EnableNETAnalyzers></PropertyGroup>
  <ItemGroup><PackageReference Include="xunit" Version="2.9.3"/><PackageReference Include="FsCheck.Xunit" Version="3.1.0"/><PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.12.0"/><Using Include="Xunit"/></ItemGroup>
</Project>
''')
# The copied reference keeps netstandard's analyzer policy; nullable object parameters match the net10 host BCL.
subprocess.run([sys.argv[1] if len(sys.argv) > 1 else 'dotnet', 'run', '--project', str(scratch / 'Reference.csproj'), '--', str(root)], check=True)
