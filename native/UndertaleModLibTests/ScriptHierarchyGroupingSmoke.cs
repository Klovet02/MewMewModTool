using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using Xunit;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModLibTests.AssetBrowser;

sealed class Code
{
    internal string Name;
    internal Code Parent;
    internal readonly List<Code> Children = new();
    internal Code(string name, Code parent = null)
    {
        Name = name;
        Parent = parent;
        parent?.Children.Add(this);
    }
}
sealed class Script
{
    internal string Name;
    internal Code Code;
    internal Script(string name, Code code)
    {
        Name = name;
        Code = code;
    }
}
public class ScriptHierarchyGroupingSmoke
{
    static void Check(bool yes, string message)
    {
        if (!yes)
            throw new Exception(message);
    }

    [Fact]
    public void Main()
    {
        var root = new Code("gml_GlobalScript_group");
        var first = new Code("gml_Script_first", root);
        var second = new Code("gml_Script_second", root);
        var unrelated = new Code("gml_Object_object_Create_0");
        var childrenFirst = new[] {
            new Script("first", first),
            new Script("second", second),
            new Script("group", root),
            new Script("orphan", null)
        };
        var grouped = ScriptHierarchyGrouping<Code, Script>.make(
            childrenFirst, script => script.Code, code => code.Parent);
        Check(grouped.ContainerCount == 1, "all child scripts form one container");
        Check(grouped.Shows(childrenFirst[2]), "direct container script preferred");
        Check(!grouped.Shows(childrenFirst[0]) && !grouped.Shows(childrenFirst[1]),
            "child SCPT records are not duplicate parents");
        Check(grouped.Shows(childrenFirst[3]), "script without code remains accessible");
        Check(grouped.OwnsCode(root) && grouped.OwnsCode(first) && grouped.OwnsCode(second),
            "CODE roots and child entries are excluded from the duplicate Code display");
        Check(!grouped.OwnsCode(unrelated), "unrelated CODE remains in Code category");
        var childOnly = ScriptHierarchyGrouping<Code, Script>.make(
            childrenFirst.Take(2), script => script.Code, code => code.Parent);
        Check(childOnly.ContainerCount == 1 && childOnly.Shows(childrenFirst[0]),
            "a container can still be represented without a direct SCPT entry");
        var single = new Code("gml_GlobalScript_i_ds");
        var singleChild = new Code("gml_Script_i_ds", single);
        Check(script_tree.VisibleChildren(single.Children).Count == 0,
            "one-function script renders without duplicate nesting");
        Check(single.Children.Count == 1 && ReferenceEquals(single.Children[0], singleChild),
            "flattening does not remove or relink actual function CODE");
        Check(script_tree.VisibleChildren(new List<Code>()).Count == 0,
            "empty script renders without a spurious expander");
        Check(script_tree.VisibleChildren(root.Children).Count == 2,
            "multi-function script retains expandable children");
        Check(ReferenceEquals(script_tree.VisibleChildren(root.Children)[0], first),
            "multi-function child navigation keeps original CODE resource identity");
        Check(script_tree.VisibleChildren<Code>(null).Count == 0,
            "scripts without a compiled CODE root do not receive a phantom child");
        var oneFunctionScript = new Script("i_ds", single);
        var oneFunctionGroup = ScriptHierarchyGrouping<Code, Script>.make(
            new[] { oneFunctionScript }, script => script.Code, code => code.Parent);
        Check(oneFunctionGroup.Shows(oneFunctionScript) &&
              oneFunctionGroup.OwnsCode(singleChild) &&
              script_tree.VisibleChildren(single.Children).Count == 0,
            "a single-function script stays owned and clickable without a duplicate leaf");
        var eventRoot = new Code("gml_Object_obj_mainchara_Create_0");
        var eventFunction = new Code("gml_Script_update_player", eventRoot);
        var nestedEventFunction = new Code("gml_Script_nested", eventFunction);
        var eventScript = new Script("update_player", eventFunction);
        var nestedEventScript = new Script("nested", nestedEventFunction);
        var withObjectFunctions = ScriptHierarchyGrouping<Code, Script>.make(
            childrenFirst.Concat(new[] { eventScript, nestedEventScript }),
            script => script.Code, code => code.Parent,
            code => code.Name.StartsWith("gml_GlobalScript_", StringComparison.Ordinal));
        Check(withObjectFunctions.ContainerCount == 1 && withObjectFunctions.Shows(childrenFirst[2]),
            "global script grouping is unchanged by event functions");
        Check(!withObjectFunctions.Shows(eventScript) && !withObjectFunctions.Shows(nestedEventScript),
            "object-local functions do not create a Script container");
        Check(!withObjectFunctions.OwnsCode(eventRoot) && !withObjectFunctions.OwnsCode(eventFunction) &&
            !withObjectFunctions.OwnsCode(nestedEventFunction),
            "event root and its functions are not hidden as script-owned code");
        Check(ReferenceEquals(eventFunction.Parent, eventRoot) &&
            ReferenceEquals(nestedEventFunction.Parent, eventFunction),
            "filtering does not alter compiled function relationships");
        Console.WriteLine("Script hierarchy grouping tests: PASS");
    }

    [Fact]
    public void ChildRowsRemainConsistentAcrossCompilationAndRollback()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var method = data.Strings.MakeString("method");
        data.Functions.Add(new UndertaleFunction { Name = method, NameStringID = data.Strings.IndexOf(method) });
        var root = new UndertaleCode { Name = data.Strings.MakeString("gml_GlobalScript_child_probe") };
        data.Code.Add(root);
        string source(int count) => string.Join("\n", Enumerable.Range(0, count)
            .Select(i => $"function child_probe_{i}() {{ return {i}; }}"));
        var compiler = new CompileGroup(data);
        void compile(int count)
        {
            compiler.QueueCodeReplace(root, source(count));
            var result = compiler.Compile();
            Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));
        }

        compile(4);
        Assert.Equal(4, root.ChildEntries.Count);
        var visible = new ObservableCollection<UndertaleCode>(
            script_tree.VisibleChildren(root.ChildEntries));
        var replay = visible.ToList();
        int changes = 0;
        visible.CollectionChanged += (_, e) =>
        {
            ++changes;
            switch (e.Action)
            {
                case NotifyCollectionChangedAction.Add:
                    replay.Insert(e.NewStartingIndex, (UndertaleCode)e.NewItems![0]!);
                    break;
                case NotifyCollectionChangedAction.Remove:
                    Assert.Same(replay[e.OldStartingIndex], e.OldItems![0]);
                    replay.RemoveAt(e.OldStartingIndex);
                    break;
                case NotifyCollectionChangedAction.Move:
                    var moved = replay[e.OldStartingIndex];
                    Assert.Same(moved, e.OldItems![0]);
                    replay.RemoveAt(e.OldStartingIndex);
                    replay.Insert(e.NewStartingIndex, moved);
                    break;
                default:
                    throw new InvalidOperationException(e.Action.ToString());
            }
            Assert.Equal(replay, visible);
        };

        var original = root.ChildEntries.ToArray();
        compile(5);
        Assert.Equal(5, root.ChildEntries.Count);
        Assert.Equal(original, visible);
        Assert.Equal(0, changes);
        Assert.True(script_tree.VisibleChildren(root.ChildEntries, visible));
        Assert.Equal(root.ChildEntries, visible);
        Assert.Equal(1, changes);
        Assert.Equal(original, visible.Take(4));
        Assert.False(script_tree.VisibleChildren(root.ChildEntries, visible));
        Assert.Equal(1, changes);

        compiler.QueueCodeReplace(root, source(6));
        Assert.Throws<InvalidOperationException>(() => compiler.compile_transactional(null, () =>
        {
            Assert.Equal(6, root.ChildEntries.Count);
            Assert.True(script_tree.VisibleChildren(root.ChildEntries, visible));
            Assert.Equal(6, visible.Count);
            throw new InvalidOperationException("reject test compile");
        }));
        Assert.False(data.ToolInfo.rollback_failed);
        Assert.Equal(5, root.ChildEntries.Count);
        Assert.Equal(6, visible.Count);
        Assert.True(script_tree.VisibleChildren(root.ChildEntries, visible));
        Assert.Equal(root.ChildEntries, visible);

        compile(1);
        Assert.Single(root.ChildEntries);
        Assert.True(script_tree.VisibleChildren(root.ChildEntries, visible));
        Assert.Empty(visible);
        compile(2);
        Assert.True(script_tree.VisibleChildren(root.ChildEntries, visible));
        Assert.Equal(root.ChildEntries, visible);
        compile(0);
        Assert.Empty(root.ChildEntries);
        Assert.True(script_tree.VisibleChildren(root.ChildEntries, visible));
        Assert.Empty(visible);
    }

    [Fact]
    public void ChildRowsUseNotificationsForSameCountReplacementAndReordering()
    {
        var root = new Code("root");
        var first = new Code("first", root);
        var second = new Code("second", root);
        var third = new Code("third", root);
        var snapshot = script_tree.VisibleChildren(root.Children);
        var visible = new ObservableCollection<Code>(snapshot);
        var changes = new List<NotifyCollectionChangedAction>();
        visible.CollectionChanged += (_, e) => changes.Add(e.Action);

        root.Children.Remove(second);
        var fourth = new Code("fourth", root);
        Assert.Equal(new[] { first, second, third }, snapshot);
        Assert.Equal(new[] { first, second, third }, visible);
        Assert.True(script_tree.VisibleChildren(root.Children, visible));
        Assert.Equal(new[] { first, third, fourth }, visible);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Add }, changes);

        changes.Clear();
        root.Children.Reverse();
        Assert.True(script_tree.VisibleChildren(root.Children, visible));
        Assert.Equal(new[] { fourth, third, first }, visible);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Move, NotifyCollectionChangedAction.Move }, changes);
        Assert.False(script_tree.VisibleChildren(root.Children, visible));
    }

}
