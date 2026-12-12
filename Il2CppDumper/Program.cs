using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using BepInEx.Unity.IL2CPP.Metadata;

namespace Il2CppDumper
{
    class Program
    {
        private static Config config;

        static int Main(string[] args)
        {
            if (args.Length != 2)
            {
                Console.Error.WriteLine("用法：Il2CppDumper <枪火重生游戏根目录> <新的输出目录>");
                return 2;
            }
            try
            {
                var game = Path.GetFullPath(args[0]);
                var output = Path.GetFullPath(args[1]);
                if (Directory.Exists(output) || File.Exists(output))
                    throw new IOException($"输出路径已存在：{output}");

                config = JsonSerializer.Deserialize<Config>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "config.json")));
                var assembly = Path.Combine(game, "GameAssembly.dll");
                var data = Path.Combine(game, "Gunfire Reborn_Data", "il2cpp_data");
                var bytes = PackedMetadataProvider.Read(assembly, data, Console.WriteLine);
                var metadata = new Metadata(new MemoryStream(bytes));
                Console.WriteLine($"Metadata version: {metadata.Version}");
                var il2Cpp = new PE(new MemoryStream(File.ReadAllBytes(assembly)));
                il2Cpp.SetProperties(config.ForceIl2CppVersion ? config.ForceVersion : metadata.Version, metadata.metadataUsagesCount);
                if (!il2Cpp.PlusSearch(metadata.methodDefs.Count(m => m.methodIndex >= 0), metadata.typeDefs.Length, metadata.imageDefs.Length)
                    && !il2Cpp.Search() && !il2Cpp.SymbolSearch())
                    throw new InvalidDataException("无法定位当前游戏版本的 IL2CPP 注册表。");

                var staging = output + ".partial-" + Guid.NewGuid().ToString("N");
                Directory.CreateDirectory(staging);
                try
                {
                    File.WriteAllBytes(Path.Combine(staging, "global-metadata.dat"), bytes);
                    Dump(metadata, il2Cpp, staging + Path.DirectorySeparatorChar);
                    Directory.Move(staging, output);
                }
                finally
                {
                    if (Directory.Exists(staging))
                        Directory.Delete(staging, true);
                }
                Console.WriteLine($"导出完成：{output}");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 1;
            }
        }

        private static void Dump(Metadata metadata, Il2Cpp il2Cpp, string outputDir)
        {
            Console.WriteLine("Dumping...");
            var executor = new Il2CppExecutor(metadata, il2Cpp);
            var decompiler = new Il2CppDecompiler(executor);
            decompiler.Decompile(config, outputDir);
            Console.WriteLine("Done!");
            if (config.GenerateStruct)
            {
                Console.WriteLine("Generate struct...");
                var scriptGenerator = new StructGenerator(executor);
                scriptGenerator.WriteScript(outputDir);
                Console.WriteLine("Done!");
            }
            if (config.GenerateDummyDll)
            {
                Console.WriteLine("Generate dummy dll...");
                DummyAssemblyExporter.Export(executor, outputDir, config.DummyDllAddToken);
                Console.WriteLine("Done!");
            }
        }
    }
}
