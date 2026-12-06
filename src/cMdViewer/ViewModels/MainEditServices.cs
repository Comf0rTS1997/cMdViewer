using cMdViewer.Core.Documents;
using cMdViewer.Core.Editing;
using cMdViewer.Services;

namespace cMdViewer.ViewModels;

/// <summary>What a tab needs to edit its document, grouped so the view model's constructor stays readable.</summary>
public sealed record MainEditServices(IMarkdownEditorFactory Editors, IDocumentWriter Writer, IUnsavedChangesPrompt Prompt, MainEditPolicy Policy);
