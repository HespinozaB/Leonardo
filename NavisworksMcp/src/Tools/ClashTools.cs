using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace NavisworksMcp.Tools;

/// <summary>
/// Clash Detective (solo Navisworks Manage). Todo lo que toca tipos de Clash está en esta clase: si falta
/// Autodesk.Navisworks.Clash.dll, falla solo la herramienta, no el plugin.
/// </summary>
internal static class ClashTools
{
	private static DocumentClash Clash(Document doc) =>
		doc.GetClash() ?? throw new ToolException("Clash Detective no está disponible en este documento.");

	private static IEnumerable<ClashTest> AllTests(GroupItem group)
	{
		foreach (SavedItem item in group.Children)
		{
			if (item is ClashTest test)
			{
				yield return test;
			}
			else if (item is GroupItem folder)
			{
				foreach (ClashTest nested in AllTests(folder))
				{
					yield return nested;
				}
			}
		}
	}

	private static IEnumerable<ClashResult> AllResults(GroupItem group, string groupName = null)
	{
		foreach (SavedItem item in group.Children)
		{
			if (item is ClashResult result)
			{
				yield return result;
			}
			else if (item is ClashResultGroup sub)
			{
				foreach (ClashResult nested in AllResults(sub, sub.DisplayName))
				{
					yield return nested;
				}
			}
		}
	}

	private static ClashTest FindTest(DocumentClash clash, string name)
	{
		List<ClashTest> tests = AllTests(clash.TestsData.Value.TestsRoot).ToList();
		return tests.FirstOrDefault(t => string.Equals(t.DisplayName, name, StringComparison.OrdinalIgnoreCase))
			?? tests.FirstOrDefault(t => string.Equals(t.Guid.ToString(), name, StringComparison.OrdinalIgnoreCase))
			?? throw new ToolException($"No existe la prueba de conflictos '{name}'. Pruebas: " +
				string.Join(", ", tests.Select(t => t.DisplayName)));
	}

	private static ClashResult FindResult(ClashTest test, string name) =>
		AllResults(test).FirstOrDefault(r => string.Equals(r.DisplayName, name, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(r.Guid.ToString(), name, StringComparison.OrdinalIgnoreCase))
		?? throw new ToolException($"No existe el conflicto '{name}' en la prueba '{test.DisplayName}'.");

	public static object ListTests(Args a)
	{
		Items items = Items.ForModel();
		DocumentClash clash = Clash(items.Doc);
		var tests = AllTests(clash.TestsData.Value.TestsRoot).Select(t =>
		{
			List<ClashResult> results = AllResults(t).ToList();
			return (object)new JObj()
				.Set("name", t.DisplayName)
				.Set("guid", t.Guid.ToString())
				.Set("status", t.Status.ToString())
				.Set("type", t.TestType.ToString())
				.Set("tolerance", t.Tolerance)
				.Set("last_run", t.LastRun?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
				.Set("results", results.Count)
				.Set("by_status", results.GroupBy(r => r.Status.ToString()).ToDictionary(g => g.Key, g => (object)g.Count()));
		}).ToList();
		return new JObj().Set("count", tests.Count).Set("tests", tests);
	}

	public static object RunTests(Args a)
	{
		Items items = Items.ForModel();
		DocumentClash clash = Clash(items.Doc);
		string name = a.Str("test_name");
		if (name == null)
		{
			clash.TestsData.TestsRunAllTests();
		}
		else
		{
			clash.TestsData.TestsRunTest(FindTest(clash, name));
		}

		return ListTests(a);
	}

	public static object Results(Args a)
	{
		Items items = Items.ForModel();
		DocumentClash clash = Clash(items.Doc);
		ClashTest test = FindTest(clash, a.Required("test_name"));
		List<string> statuses = a.StrList("status").Select(s => s.ToLowerInvariant()).ToList();
		int max = a.Int("max_results", 50, 1, 2000);
		bool withItems = a.Bool("include_items", true);

		var list = new List<object>();
		int total = 0;
		foreach (ClashResult r in AllResults(test))
		{
			if (statuses.Count > 0 && !statuses.Contains(r.Status.ToString().ToLowerInvariant()))
			{
				continue;
			}

			if (total++ >= max)
			{
				continue;
			}

			var o = new JObj()
				.Set("name", r.DisplayName)
				.Set("guid", r.Guid.ToString())
				.Set("status", r.Status.ToString())
				.Set("distance", Math.Round(r.Distance, 6))
				.Set("center", Items.Point(r.Center))
				.Set("description", r.Description)
				.Set("assigned_to", AssignedName(r))
				.Set("created", r.CreatedTime?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
			if (withItems)
			{
				o.Set("item1", r.Item1 == null ? null : Brief(items, r.Item1));
				o.Set("item2", r.Item2 == null ? null : Brief(items, r.Item2));
			}

			list.Add(o);
		}

		var result = new JObj().Set("test", test.DisplayName).Set("count", total).Set("returned", list.Count);
		if (total > list.Count)
		{
			result.Set("truncated", true);
		}

		return result.Set("results", list);
	}

#if CLASH_ASSIGNEE
	private static string AssignedName(ClashResult r) => r.AssignedTo != null && r.AssignedTo.Assigned ? r.AssignedTo.DisplayName : null;
#else
	private static string AssignedName(ClashResult r) => string.IsNullOrEmpty(r.AssignedTo) ? null : r.AssignedTo;
#endif

	private static JObj Brief(Items items, ModelItem item)
	{
		// El elemento con nombre más útil suele ser el primer antepasado "compuesto" (el objeto de Revit, etc.).
		ModelItem named = item.AncestorsAndSelf.FirstOrDefault(i => i.IsComposite) ?? item;
		return new JObj()
			.Set("id", items.IdOf(item))
			.Set("name", named.DisplayName)
			.Set("type", named.ClassDisplayName)
			.Set("path", string.Join(" > ", item.AncestorsAndSelf.Reverse().Skip(1).Take(4).Select(i => i.DisplayName)));
	}

	public static object Focus(Args a)
	{
		Items items = Items.ForModel();
		DocumentClash clash = Clash(items.Doc);
		ClashTest test = FindTest(clash, a.Required("test_name"));
		ClashResult result = FindResult(test, a.Required("result_name"));

		var both = new ModelItemCollection();
		if (result.Item1 != null)
		{
			both.Add(result.Item1);
		}

		if (result.Item2 != null)
		{
			both.Add(result.Item2);
		}

		items.Doc.CurrentSelection.CopyFrom(both);
		if (both.Count > 0)
		{
			ViewTools.ZoomToBox(items.Doc, both.BoundingBox());
		}

		return new JObj().Set("test", test.DisplayName).Set("result", result.DisplayName).Set("selected_items", both.Count);
	}

	public static object UpdateResult(Args a)
	{
		Items items = Items.ForModel();
		DocumentClash clash = Clash(items.Doc);
		ClashTest test = FindTest(clash, a.Required("test_name"));
		ClashResult result = FindResult(test, a.Required("result_name"));
		DocumentClashTests data = clash.TestsData;

		string status = a.Str("status");
		if (status != null)
		{
			if (!Enum.TryParse(status, true, out ClashResultStatus parsed))
			{
				throw new ToolException("status debe ser New, Active, Reviewed, Approved o Resolved.");
			}

			#if CLASH_ASSIGNEE
			data.TestsEditResultStatus(result, parsed, new Assignee(Environment.UserName));
#else
			data.TestsEditResultStatus(result, parsed);
#endif
		}

		if (a.Has("assigned_to"))
		{
string assignee = a.Str("assigned_to");
#if CLASH_ASSIGNEE
			var who = new Assignee(assignee ?? "");
			if (assignee == null)
			{
				who.Unassign();
			}

			data.TestsEditResultAssignedTo(result, who);
#else
			data.TestsEditResultAssignedTo(result, assignee ?? "");
#endif
		}

		if (a.Has("description"))
		{
			data.TestsEditResultDescription(result, a.Str("description") ?? "");
		}

		return new JObj().Set("test", test.DisplayName).Set("result", result.DisplayName).Set("updated", true);
	}
}
