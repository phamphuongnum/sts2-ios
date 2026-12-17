using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace MegaCrit.Sts2.Core.Saves.Runs;

public static class SerializationConditionExtensions
{
	private static readonly Dictionary<Type, object?> _defaultTypeCache = new Dictionary<Type, object>();

	private static object? GetTypeDefaultValue([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type t)
	{
		if (t.IsValueType)
		{
			return Activator.CreateInstance(t);
		}
		return null;
	}

	[UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Assembly sts2 is rooted via TrimmerRootAssembly in Godot.NET.Sdk iOSNativeAOT.targets; fallback handles trimmed/abstract types safely.")] // [PORT]
	private static object? CreateDefaultInstanceSafe([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type t) // [PORT]
	{
		if (t.IsAbstract || t.IsInterface || t.ContainsGenericParameters) return null;
		try { return Activator.CreateInstance(t); } catch { return null; }
	}

	private static object? GetMemberDefaultValue(MemberInfo info)
	{
		Type? declaringType = info.DeclaringType; // [PORT]
		if (declaringType == null) return GetTypeDefaultValue(info.GetUnderlyingType()); // [PORT]
		if (!_defaultTypeCache.TryGetValue(declaringType, out object value))
		{
			value = CreateDefaultInstanceSafe(declaringType); // [PORT]
			_defaultTypeCache[declaringType] = value;
		}
		if (value == null) return GetTypeDefaultValue(info.GetUnderlyingType()); // [PORT]
		return info.MemberType switch
		{
			MemberTypes.Field => ((FieldInfo)info).GetValue(value), 
			MemberTypes.Property => ((PropertyInfo)info).GetValue(value), 
			_ => throw new ArgumentException($"Input MemberInfo must be of type FieldInfo or PropertyInfo. It was {info.MemberType} ({info.GetType()})"), 
		};
	}

	[return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
	private static Type GetUnderlyingType(this MemberInfo member)
	{
		return member.MemberType switch
		{
			MemberTypes.Field => ((FieldInfo)member).FieldType, 
			MemberTypes.Property => ((PropertyInfo)member).PropertyType, 
			_ => throw new ArgumentException($"Input MemberInfo must be of type FieldInfo or PropertyInfo. It was {member.MemberType} ({member.GetType()})"), 
		};
	}

	public static bool ShouldSerialize(this SerializationCondition condition, object? candidate, MemberInfo memberInfo)
	{
		switch (condition)
		{
		case SerializationCondition.AlwaysSave:
			return true;
		case SerializationCondition.SaveIfNotPropertyDefault:
			return !object.Equals(candidate, GetMemberDefaultValue(memberInfo));
		case SerializationCondition.SaveIfNotTypeDefault:
			return !object.Equals(candidate, GetTypeDefaultValue(memberInfo.GetUnderlyingType()));
		case SerializationCondition.SaveIfNotCollectionEmptyOrNull:
			if (!(candidate is ICollection collection))
			{
				return false;
			}
			if (collection.Count == 0)
			{
				return false;
			}
			return true;
		default:
			throw new InvalidEnumArgumentException("Invalid condition passed!");
		}
	}
}
