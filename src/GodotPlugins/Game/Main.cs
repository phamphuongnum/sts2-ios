using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Godot;
using Godot.Bridge;
using Godot.NativeInterop;

namespace GodotPlugins.Game;

internal static class Main
{
	private static void TraceInit(string line)
	{
		try
		{
			string docs = System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments);
			if (!string.IsNullOrEmpty(docs))
			{
				File.AppendAllText(Path.Combine(docs, "csharp_init.txt"),
					DateTime.UtcNow.ToString("HH:mm:ss.fff") + " " + line + "\n");
			}
		}
		catch
		{
		}
	}

	[UnmanagedCallersOnly(EntryPoint = "godotsharp_game_main_init")]
	private static godot_bool InitializeFromGameProject(nint godotDllHandle, nint outManagedCallbacks, nint unmanagedCallbacks, int unmanagedCallbacksSize)
	{
		TraceInit("1. godotsharp_game_main_init entered");
		try
		{
			DllImportResolver resolver = new GodotDllImportResolver(godotDllHandle).OnResolveDllImport;
			Assembly assembly = typeof(GodotObject).Assembly;
			NativeLibrary.SetDllImportResolver(assembly, resolver);
			TraceInit("2. DllImportResolver set");
			NativeFuncs.Initialize(unmanagedCallbacks, unmanagedCallbacksSize);
			TraceInit("3. NativeFuncs initialized");
			ManagedCallbacks.Create(outManagedCallbacks);
			TraceInit("4. ManagedCallbacks created");
			ScriptManagerBridge.LookupScriptsInAssembly(typeof(GodotPlugins.Game.Main).Assembly);
			TraceInit("5. LookupScriptsInAssembly ok");
			return godot_bool.True;
		}
		catch (Exception value)
		{
			TraceInit("ERROR: " + value);
			Console.Error.WriteLine(value);
			return GodotBoolExtensions.ToGodotBool(@bool: false);
		}
	}
}
