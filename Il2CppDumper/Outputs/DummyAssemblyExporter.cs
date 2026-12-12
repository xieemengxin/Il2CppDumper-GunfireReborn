using System.IO;

namespace Il2CppDumper
{
    public static class DummyAssemblyExporter
    {
        public static void Export(Il2CppExecutor il2CppExecutor, string outputDir, bool addToken)
        {
            var directory = Directory.CreateDirectory(Path.Combine(outputDir, "DummyDll"));
            var dummy = new DummyAssemblyGenerator(il2CppExecutor, addToken);
            foreach (var assembly in dummy.Assemblies)
            {
                var name = assembly.MainModule.Name;
                if (name != Path.GetFileName(name))
                    throw new InvalidDataException($"Invalid assembly file name: {name}");
                assembly.Write(Path.Combine(directory.FullName, name));
            }
        }
    }
}
