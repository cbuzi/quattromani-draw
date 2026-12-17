using Quattromani.Core;

namespace Quattromani.Mcp;

/// <summary>One open document (a tab of the app), with the services the tools need to act on it.</summary>
public sealed record OpenDocument(string Id, string Name, string? FilePath, bool Modified, bool Active,
    CommandBus Bus, IFileService Files, IDocumentRenderer Renderer, ISelectionService Selection);

/// <summary>The open documents: implemented by the app. Can be called from any thread.</summary>
public interface IWorkspace
{
    IReadOnlyList<OpenDocument> List();
    /// <summary>The document with this id; null = the active one (in front of the user). Unknown id: <see cref="CommandException"/> that lists the valid ones.</summary>
    OpenDocument Resolve(string? id);
    /// <summary>Brings a document to the front.</summary>
    OpenDocument Activate(string id);
    /// <summary>New empty document in a new tab, which becomes the active one.</summary>
    OpenDocument New();
    /// <summary>Opens a file in a new tab (or in the active one if it is a new, untouched document); if it is already open its tab is activated.</summary>
    OpenDocument Open(string path);
}
