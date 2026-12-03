using TinyClips.Core.Editing;

namespace TinyClips.Core.Tests;

public sealed class AnnotationEditHistoryTests
{
    [Fact]
    public void CreateEditDeleteUndoRedoKeepsOrderAndDiscardsRedoAfterNewEdit()
    {
        var history = new AnnotationEditHistory<string>("", StringComparer.Ordinal);
        history.Record("A");
        history.Record("A,B");
        history.Record("A,B edited");
        history.Record("A");

        Assert.Equal("A,B edited", history.Undo());
        Assert.Equal("A,B", history.Undo());
        Assert.Equal("A,B edited", history.Redo());
        Assert.Equal("A", history.Redo());
        Assert.Equal("A,B edited", history.Undo());
        history.Record("A,B moved");
        Assert.False(history.CanRedo);
        Assert.Equal("A,B edited", history.Undo());
    }

    [Fact]
    public void GestureIsOneStepAndNoOpDoesNotCreateHistory()
    {
        var history = new AnnotationEditHistory<int>(0, EqualityComparer<int>.Default);
        history.BeginGroup();
        history.Record(1);
        history.Record(2);
        history.Record(3);
        history.EndGroup();
        Assert.Equal(0, history.Undo());
        Assert.False(history.CanUndo);
        Assert.Equal(3, history.Redo());

        history.BeginGroup();
        history.Record(4);
        history.Record(3);
        history.EndGroup();
        Assert.Equal(0, history.Undo());
    }

    [Fact]
    public void CopyPreservesUndoAndRedoIndependently()
    {
        var history = new AnnotationEditHistory<int>(0, EqualityComparer<int>.Default);
        history.Record(1);
        history.Record(2);
        history.Undo();
        var copy = history.Copy();
        history.Record(3);
        Assert.Equal(2, copy.Redo());
        Assert.Equal(1, history.Undo());
    }

    [Fact]
    public void BoundedHistoryRetainsLatestStepsAndCoalescesAtCapacity()
    {
        var history = new AnnotationEditHistory<int>(0, EqualityComparer<int>.Default, capacity: 2);
        history.Record(1);
        history.Record(2);
        history.BeginGroup();
        history.Record(3);
        history.Record(4);
        history.EndGroup();
        Assert.Equal(2, history.Undo());
        Assert.Equal(1, history.Undo());
        Assert.False(history.CanUndo);
        Assert.Equal(2, history.Redo());
        Assert.Equal(4, history.Redo());
    }
}
