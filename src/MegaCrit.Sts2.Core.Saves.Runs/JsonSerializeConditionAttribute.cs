using System;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization.Metadata;

namespace MegaCrit.Sts2.Core.Saves.Runs;

public class JsonSerializeConditionAttribute : Attribute
{
	public readonly SerializationCondition defaultBehaviour;

	public JsonSerializeConditionAttribute(SerializationCondition defaultBehaviour)
	{
		this.defaultBehaviour = defaultBehaviour;
	}

	public static void CheckJsonSerializeConditionsModifier(JsonTypeInfo typeInfo)
	{
		if (typeInfo.Kind != JsonTypeInfoKind.Object)
		{
			return;
		}
		foreach (JsonPropertyInfo property in typeInfo.Properties)
		{
			ICustomAttributeProvider? attributeProvider = property.AttributeProvider;
			JsonSerializeConditionAttribute attr = ((attributeProvider != null) ? attributeProvider.GetCustomAttributes(inherit: true).OfType<JsonSerializeConditionAttribute>().FirstOrDefault() : null);
			if (attr == null)
			{
				continue;
			}
			ICustomAttributeProvider attributeProvider2 = property.AttributeProvider;
			MemberInfo memberInfo = attributeProvider2 as MemberInfo;
			if ((object)memberInfo != null)
			{
				property.ShouldSerialize = (object _, object? c) => attr.defaultBehaviour.ShouldSerialize(c, memberInfo);
			}
		}
	}
}
