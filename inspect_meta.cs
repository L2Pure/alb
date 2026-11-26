using System;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

class Program
{
    static void Main()
    {
        using var stream = File.OpenRead(@"C:\Albion\albion_game\BepInEx\interop\Albion.dll");
        using var peReader = new PEReader(stream);
        var metadata = peReader.GetMetadataReader();
        
        foreach (var typeDefHandle in metadata.TypeDefinitions)
        {
            var typeDef = metadata.GetTypeDefinition(typeDefHandle);
            var typeName = metadata.GetString(typeDef.Name);
            if (typeName.Contains("Respawn") || typeName.Contains("Death") || typeName == "agj")
            {
                Console.WriteLine("Type: " + typeName);
                foreach (var fieldHandle in typeDef.GetFields())
                {
                    var field = metadata.GetFieldDefinition(fieldHandle);
                    Console.WriteLine("  Field: " + metadata.GetString(field.Name));
                }
            }
        }
    }
}
