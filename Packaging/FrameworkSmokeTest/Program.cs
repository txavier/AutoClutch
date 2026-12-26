using System;
using System.Runtime.Versioning;
using AutoClutch.Controller;
using AutoClutch.Core;
using AutoClutch.Core.Interfaces;
using AutoClutch.Log.Services;
using AutoClutch.Repo;

internal static class Program
{
    private sealed class Entity
    {
        public Entity() { }
    }

    private static void Main()
    {
        Check(typeof(IService<Entity>), "Auto.Core", "v4.5");
        Check(typeof(EFRepository<Entity>), "Auto.Repo", "v4.5");
        Check(typeof(EFService<Entity>), "Auto.Service", "v4.5");
        Check(typeof(UserActionLogService), "Auto.Log", "v4.5");
        Check(typeof(ODataApiController<Entity>), "Auto.ODataBaseController", "v4.5");
#if NET452
        Check(typeof(BaseApiController<Entity>), "Auto.Controller", "v4.5.2");
#endif
    }

    private static void Check(Type type, string name, string frameworkVersion)
    {
        var assembly = type.Assembly;
        var target = (TargetFrameworkAttribute)Attribute.GetCustomAttribute(assembly, typeof(TargetFrameworkAttribute));
        if (assembly.GetName().Name != name || target == null || target.FrameworkName != ".NETFramework,Version=" + frameworkVersion)
        {
            throw new InvalidOperationException("Unexpected asset for " + type.FullName + ": " + assembly.FullName);
        }
        Console.WriteLine("Loaded " + name + " from " + target.FrameworkName);
    }
}