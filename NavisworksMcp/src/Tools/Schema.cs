using System.Collections.Generic;
using System.Linq;

namespace NavisworksMcp.Tools;

/// <summary>Construcción compacta de JSON Schema para las herramientas.</summary>
internal static class S
{
	public static JObj Object(params Prop[] props)
	{
		var properties = new JObj();
		foreach (Prop p in props)
		{
			properties[p.Name] = p.Schema;
		}

		var schema = new JObj().Set("type", "object").Set("properties", properties);
		List<string> required = props.Where(p => p.Required).Select(p => p.Name).ToList();
		if (required.Count > 0)
		{
			schema.Set("required", required);
		}

		return schema.Set("additionalProperties", false);
	}

	public static Prop P(string name, JObj schema, bool required = false) => new Prop { Name = name, Schema = schema, Required = required };

	public static JObj Str(string description) => new JObj().Set("type", "string").Set("description", description);

	public static JObj Int(string description, int? def = null, int? min = null, int? max = null)
	{
		var o = new JObj().Set("type", "integer").Set("description", description);
		if (def.HasValue)
		{
			o.Set("default", def.Value);
		}

		if (min.HasValue)
		{
			o.Set("minimum", min.Value);
		}

		if (max.HasValue)
		{
			o.Set("maximum", max.Value);
		}

		return o;
	}

	public static JObj Num(string description) => new JObj().Set("type", "number").Set("description", description);

	public static JObj Bool(string description, bool def) => new JObj().Set("type", "boolean").Set("description", description).Set("default", def);

	public static JObj Enum(string description, params string[] values) =>
		new JObj().Set("type", "string").Set("description", description).Set("enum", values.ToList());

	public static JObj StrArray(string description) =>
		new JObj().Set("type", "array").Set("description", description).Set("items", new JObj().Set("type", "string"));

	/// <summary>Especificación de búsqueda reutilizada por varias herramientas.</summary>
	public static JObj SearchSpec(string description)
	{
		JObj condition = Object(
			P("category", Str("Categoría (pestaña de propiedades), p. ej. \"Elemento\"/\"Item\", \"Elementos\"/\"Element\", \"Revit Type\".")),
			P("property", Str("Propiedad dentro de la categoría, p. ej. \"Nombre\"/\"Name\", \"Category\", \"Level\". Si se omite, se comprueba solo la categoría.")),
			P("operator", Enum("Comparación. Por defecto 'contains' si hay value, si no 'exists'. Las numéricas usan las unidades internas del modelo.",
				"contains", "equals", "not_equals", "wildcard", "exists", "not_exists",
				"greater_than", "greater_or_equal", "less_than", "less_or_equal")),
			P("value", Str("Valor a comparar (texto; para comparaciones numéricas, un número). En 'wildcard' se admiten * y ?.")),
			P("ignore_case", Bool("Ignorar mayúsculas/minúsculas en textos.", true)),
			P("match_by", Enum("Comparar por nombre visible (localizado) o por nombre interno (p. ej. LcOaNode / LcOaSceneBaseUserName).", "display", "internal")));

		return Object(
				P("name_contains", Str("Atajo: el nombre del elemento contiene este texto.")),
				P("conditions", new JObj().Set("type", "array").Set("description", "Condiciones que deben cumplirse todas (AND).").Set("items", condition)),
				P("within_item_ids", StrArray("Buscar solo dentro de estos elementos (por defecto, en todos los modelos).")),
				P("prune_below_match", Bool("Si un elemento coincide, no devolver además sus descendientes.", true)))
			.Set("description", description);
	}

	/// <summary>Propiedades comunes para elegir elementos: item_ids, search o la selección actual.</summary>
	public static Prop[] Targets(string verb) => new[]
	{
		P("item_ids", StrArray($"Elementos a {verb} (ids de get_model_tree/search_items/get_selection).")),
		P("search", SearchSpec($"Alternativa a item_ids: {verb} los elementos que cumplan esta búsqueda.")),
	};

	public static Prop[] With(Prop[] first, params Prop[] rest) => first.Concat(rest).ToArray();
}

internal sealed class Prop
{
	public string Name;

	public JObj Schema;

	public bool Required;
}
