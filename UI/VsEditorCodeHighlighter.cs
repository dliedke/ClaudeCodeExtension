/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Colours chat code blocks the way the Visual Studio editor would: Roslyn for C# and VB, the editor's own
 *          classifiers (language services, TextMate grammars) for the rest, Fonts and Colors of the Text Editor
 *
 * *******************************************************************************************************************/

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace ClaudeCodeVS.UI
{
    /// <summary>
    /// The <see cref="ICodeHighlighter"/> inside Visual Studio. Every language gets the first of these routes that
    /// colours anything, remembered per fence language for the session:
    /// <list type="number">
    /// <item>Roslyn (C#, VB): the editor's Classifier over a one-document AdhocWorkspace. The editor classifiers
    /// give nothing for these: Roslyn only classifies documents of a workspace.</item>
    /// <item>The language's own content type (TypeScript, JSON, HTML, CSS, YAML, Razor ...) in a text buffer
    /// with a document (Document), or with an unhosted text view as well (View: JSON only answers that way).</item>
    /// <item>"code++", Visual Studio's TextMate content type, with the grammar picked from the document's file
    /// name (Python, PowerShell, SQL, C++, Rust, Go, Java, bash, XML, XAML ...).</item>
    /// </list>
    /// Colours come from the Text Editor's Fonts and Colors; a classification drawn in the plain text colour is
    /// left out. Measurements in docs/PERFORMANCE.md, section 3.
    /// </summary>
    internal sealed class VsEditorCodeHighlighter : ICodeHighlighter
    {
        internal enum Strategy
        {
            Document,
            View
        }

        /// <summary>One way of colouring a language: Roslyn, or a content type with a strategy.</summary>
        private sealed class Route
        {
            public string RoslynLanguage;
            public IContentType ContentType;
            public Strategy Strategy;
            public string File;
        }

        /// <summary>
        /// How long one editor classification may take, and how long its answer must stay unchanged before it
        /// counts as final (classifiers that answer late raise ClassificationChanged). Measured: answers come in
        /// 0-400 ms, a route that answers nothing costs the whole timeout once per language and session.
        /// </summary>
        private const int ClassifyTimeoutMs = 1500;
        private const int ClassifyQuietMs = 200;

        /// <summary>Colour changes come in bursts (a theme switch changes many items): one notice after the last.</summary>
        private const int ColorsChangedDelayMs = 300;

        private readonly IComponentModel _componentModel;
        private readonly IContentTypeRegistryService _contentTypes;
        private readonly IFileExtensionRegistryService _extensions;
        private readonly IFileToContentTypeService _fileToContentType;
        private readonly ITextBufferFactoryService _bufferFactory;
        private readonly ITextDocumentFactoryService _documentFactory;
        private readonly IClassifierAggregatorService _classifierAggregator;
        private readonly IViewClassifierAggregatorService _viewClassifierAggregator;
        private readonly ITextEditorFactoryService _editorFactory;
        private readonly IClassificationTypeRegistryService _classificationRegistry;
        private readonly IClassificationFormatMap _formatMap;
        private readonly DispatcherTimer _colorsChangedTimer;

        /// <summary>The working route per normalized fence language; null: nothing colours it.</summary>
        private readonly Dictionary<string, Route> _routes = new Dictionary<string, Route>(StringComparer.Ordinal);

        private static readonly string FakeFolder = Path.Combine(Path.GetTempPath(), "ClaudeCodeExtension-code");

        private VsEditorCodeHighlighter(IComponentModel componentModel)
        {
            _componentModel = componentModel;
            _contentTypes = componentModel.GetService<IContentTypeRegistryService>();
            _extensions = componentModel.GetService<IFileExtensionRegistryService>();
            _bufferFactory = componentModel.GetService<ITextBufferFactoryService>();
            _documentFactory = componentModel.GetService<ITextDocumentFactoryService>();
            _classifierAggregator = componentModel.GetService<IClassifierAggregatorService>();
            _viewClassifierAggregator = componentModel.GetService<IViewClassifierAggregatorService>();
            _editorFactory = componentModel.GetService<ITextEditorFactoryService>();
            _classificationRegistry = componentModel.GetService<IClassificationTypeRegistryService>();
            _formatMap = componentModel.GetService<IClassificationFormatMapService>().GetClassificationFormatMap("text");

            try
            {
                // Newer editor service: asks the providers keyed by file path too (Razor answers only there).
                _fileToContentType = componentModel.GetService<IFileToContentTypeService>();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"IFileToContentTypeService not available: {ex.Message}");
            }

            _colorsChangedTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ColorsChangedDelayMs) };
            _colorsChangedTimer.Tick += (s, e) =>
            {
                _colorsChangedTimer.Stop();
                ColorsChanged?.Invoke(this, EventArgs.Empty);
            };
            _formatMap.ClassificationFormatMappingChanged += (s, e) => RestartColorsChangedTimer();
            VSColorTheme.ThemeChanged += e => RestartColorsChangedTimer();
        }

        public event EventHandler ColorsChanged;

        /// <summary>Creates the highlighter and makes it the one the chat's code blocks use. UI thread.</summary>
        public static void Install()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (Package.GetGlobalService(typeof(SComponentModel)) is IComponentModel componentModel)
                {
                    CodeHighlighting.Install(new VsEditorCodeHighlighter(componentModel));
                }
            }
            catch (Exception ex)
            {
                // Code blocks just stay plain.
                Debug.WriteLine($"Code highlighting not available: {ex}");
            }
        }

        private void RestartColorsChangedTimer()
        {
            _colorsChangedTimer.Stop();
            _colorsChangedTimer.Start();
        }

        public async Task<IReadOnlyList<CodeHighlightSpan>> HighlightAsync(string code, string language, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            string key = CodeLanguages.Normalize(language);
            if (string.IsNullOrWhiteSpace(code) || key.Length == 0) return null;

            if (_routes.TryGetValue(key, out Route known))
            {
                return known == null ? null : await RunRouteAsync(known, code, cancellationToken);
            }

            // Roslyn loads with the first C# or VB project; until then C# and VB fall back to their TextMate
            // grammar, but that choice is not remembered, so Roslyn takes over once it is there.
            bool remember = CodeLanguages.RoslynLanguageFor(key) == null || GetRoslynHostServices() != null;
            foreach (Route candidate in CandidateRoutes(key))
            {
                List<CodeHighlightSpan> spans = await RunRouteAsync(candidate, code, cancellationToken);
                if (spans != null && spans.Count > 0)
                {
                    if (remember) _routes[key] = candidate;
                    return spans;
                }
            }

            if (remember) _routes[key] = null;
            return null;
        }

        private List<Route> CandidateRoutes(string key)
        {
            var routes = new List<Route>();
            string file = CodeLanguages.FileFor(key);

            string roslynLanguage = CodeLanguages.RoslynLanguageFor(key);
            if (roslynLanguage != null)
            {
                routes.Add(new Route { RoslynLanguage = roslynLanguage, File = file });
            }

            if (file == null)
            {
                // Unknown fence name (or one still being typed: "b" on the way to "bash"): its own content
                // type only, never the TextMate fallback.
                file = "." + key;
            }

            // Measured dead ends (docs/PERFORMANCE.md, section 3), skipped: each cost the whole timeout before the
            // route that works. C# and VB (and their own content types) never answer outside a workspace; XML,
            // XAML, MSBuild and F# content types never answer outside an open document; JSON only with a view.
            IContentType own = roslynLanguage == null && !OwnContentTypeNeverAnswers.Contains(file) ? ContentTypeFor(key, file) : null;
            if (own != null)
            {
                if (!OwnContentTypeNeedsView.Contains(file))
                {
                    routes.Add(new Route { ContentType = own, File = file, Strategy = Strategy.Document });
                }

                routes.Add(new Route { ContentType = own, File = file, Strategy = Strategy.View });
            }

            IContentType textMate = _contentTypes.GetContentType("code++");
            if (textMate != null && CodeLanguages.FileFor(key) != null &&
                !string.Equals(own?.TypeName, textMate.TypeName, StringComparison.OrdinalIgnoreCase))
            {
                routes.Add(new Route { ContentType = textMate, File = file, Strategy = Strategy.Document });
            }

            return routes;
        }

        private static readonly HashSet<string> OwnContentTypeNeverAnswers =
            new HashSet<string>(new[] { ".xml", ".xaml", ".csproj", ".targets", ".fs" }, StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> OwnContentTypeNeedsView =
            new HashSet<string>(new[] { ".json" }, StringComparer.OrdinalIgnoreCase);

        private IContentType ContentTypeFor(string key, string file)
        {
            IContentType contentType = null;
            try
            {
                contentType = _fileToContentType?.GetContentTypeForFilePath(FakePath(file));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"GetContentTypeForFilePath({file}) failed: {ex.Message}");
            }

            if (IsUseless(contentType) && file.StartsWith(".", StringComparison.Ordinal))
            {
                contentType = _extensions.GetContentTypeForExtension(file.Substring(1));
            }

            if (IsUseless(contentType))
            {
                contentType = _contentTypes.GetContentType(key);
            }

            return IsUseless(contentType) ? null : contentType;
        }

        private static bool IsUseless(IContentType contentType)
        {
            return contentType == null ||
                   string.Equals(contentType.TypeName, "UNKNOWN", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(contentType.TypeName, "text", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(contentType.TypeName, "plaintext", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A unique, never-written path ending in the extension (".py") or file name ("Dockerfile").</summary>
        private static string FakePath(string file)
        {
            string unique = Guid.NewGuid().ToString("N").Substring(0, 8);
            return file.StartsWith(".", StringComparison.Ordinal)
                ? Path.Combine(FakeFolder, "snippet-" + unique + file)
                : Path.Combine(FakeFolder, unique, file);
        }

        private async Task<List<CodeHighlightSpan>> RunRouteAsync(Route route, string code, CancellationToken cancellationToken)
        {
            if (route.RoslynLanguage != null)
            {
                return await ClassifyWithRoslynAsync(code, route.RoslynLanguage, route.File, cancellationToken);
            }

            return await ClassifyWithEditorAsync(code, route.ContentType, route.File, route.Strategy, cancellationToken);
        }

        #region Editor classifiers

        /// <summary>
        /// The code in a text buffer of <paramref name="contentType"/> with a document named after
        /// <paramref name="file"/> (TextMate picks its grammar by it), classified by the buffer's or an unhosted
        /// view's classifier aggregator. Polls until the answer has been quiet for <see cref="ClassifyQuietMs"/>.
        /// </summary>
        private async Task<List<CodeHighlightSpan>> ClassifyWithEditorAsync(string code, IContentType contentType, string file,
            Strategy strategy, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            var stopwatch = Stopwatch.StartNew();
            ITextDocument document = null;
            IWpfTextView view = null;
            IClassifier classifier = null;
            IList<ClassificationSpan> spans = null;
            long lastChangeMs = 0;
            EventHandler<ClassificationChangedEventArgs> onChanged = (s, e) => lastChangeMs = stopwatch.ElapsedMilliseconds;

            try
            {
                ITextBuffer buffer = _bufferFactory.CreateTextBuffer(code, contentType);
                document = _documentFactory.CreateTextDocument(buffer, FakePath(file));
                if (strategy == Strategy.View)
                {
                    view = _editorFactory.CreateTextView(buffer, _editorFactory.CreateTextViewRoleSet(
                        PredefinedTextViewRoles.Document, PredefinedTextViewRoles.Analyzable, PredefinedTextViewRoles.Structured));
                    classifier = _viewClassifierAggregator.GetClassifier(view);
                }
                else
                {
                    classifier = _classifierAggregator.GetClassifier(buffer);
                }

                classifier.ClassificationChanged += onChanged;
                var whole = new SnapshotSpan(buffer.CurrentSnapshot, 0, buffer.CurrentSnapshot.Length);
                long firstMs = -1;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    IList<ClassificationSpan> current = classifier.GetClassificationSpans(whole);
                    long now = stopwatch.ElapsedMilliseconds;
                    if (current.Count > 0)
                    {
                        if (firstMs < 0) firstMs = now;
                        spans = current;
                        if (now - Math.Max(lastChangeMs, firstMs) >= ClassifyQuietMs) break;
                    }

                    if (now >= ClassifyTimeoutMs) break;
                    await Task.Delay(50, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Editor classification ({contentType.TypeName}, {strategy}) failed: {ex.Message}");
            }
            finally
            {
                if (classifier != null) classifier.ClassificationChanged -= onChanged;
                (classifier as IDisposable)?.Dispose();
                try
                {
                    view?.Close();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Closing the classification view failed: {ex.Message}");
                }

                document?.Dispose();
            }

            var colored = new List<CodeHighlightSpan>();
            if (spans != null)
            {
                foreach (ClassificationSpan span in spans)
                {
                    AddColored(colored, span.Span.Start.Position, span.Span.Length, span.ClassificationType);
                }
            }

            return colored;
        }

        /// <summary>Adds the span with its Fonts and Colors foreground, unless that is the plain text colour.</summary>
        private void AddColored(List<CodeHighlightSpan> target, int start, int length, IClassificationType type)
        {
            if (type == null) return;
            var properties = _formatMap.GetTextProperties(type);
            if (properties.ForegroundBrushEmpty || !(properties.ForegroundBrush is SolidColorBrush brush)) return;
            if (_formatMap.DefaultTextProperties.ForegroundBrush is SolidColorBrush plain && plain.Color == brush.Color) return;

            target.Add(new CodeHighlightSpan(start, length, brush, type.Classification));
        }

        #endregion

        #region Roslyn (through reflection: Roslyn ships with Visual Studio, no Roslyn package in the VSIX)

        private static readonly Dictionary<string, Type> TypeCache = new Dictionary<string, Type>(StringComparer.Ordinal);

        /// <summary>A type from an assembly Visual Studio already loaded; null when none has it (yet).</summary>
        private static Type FindLoadedType(string fullName)
        {
            if (TypeCache.TryGetValue(fullName, out Type cached)) return cached;

            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic) continue;
                Type found;
                try
                {
                    found = assembly.GetType(fullName, false);
                }
                catch (Exception)
                {
                    continue;
                }

                if (found != null)
                {
                    TypeCache[fullName] = found;
                    return found;
                }
            }

            // Not remembered: the assembly may load later (Roslyn loads with the first C# or VB project).
            return null;
        }

        private static object GetProperty(object target, string name)
        {
            return target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance).GetValue(target);
        }

        /// <summary>The arguments for <paramref name="method"/>: the leading ones given, the defaults for the rest.</summary>
        private static object[] WithDefaults(MethodBase method, params object[] leading)
        {
            ParameterInfo[] parameters = method.GetParameters();
            var args = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                if (i < leading.Length)
                {
                    args[i] = leading[i];
                    continue;
                }

                ParameterInfo parameter = parameters[i];
                object value = parameter.HasDefaultValue ? parameter.DefaultValue : null;
                if (value == DBNull.Value || value == Type.Missing) value = null;
                if (value != null && parameter.ParameterType.IsEnum) value = Enum.ToObject(parameter.ParameterType, value);
                args[i] = value;
            }

            return args;
        }

        private object _roslynHostServices;

        /// <summary>The host services of the VisualStudioWorkspace (every Roslyn language service VS has); null until Roslyn loads.</summary>
        private object GetRoslynHostServices()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_roslynHostServices != null) return _roslynHostServices;

            Type workspaceType = FindLoadedType("Microsoft.VisualStudio.LanguageServices.VisualStudioWorkspace");
            if (workspaceType == null) return null;

            try
            {
                object workspace = typeof(IComponentModel).GetMethod(nameof(IComponentModel.GetService))
                    .MakeGenericMethod(workspaceType).Invoke(_componentModel, null);
                _roslynHostServices = GetProperty(GetProperty(workspace, "Services"), "HostServices");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Roslyn host services not available: {(ex as TargetInvocationException)?.InnerException ?? ex}");
            }

            return _roslynHostServices;
        }

        /// <summary>
        /// The code as the one document of an AdhocWorkspace project (mscorlib, System and System.Core
        /// referenced, so BCL types resolve), classified by Roslyn's Classifier, the one the editor uses; its
        /// classification names are the editor's, so Fonts and Colors apply as in the editor.
        /// </summary>
        private async Task<List<CodeHighlightSpan>> ClassifyWithRoslynAsync(string code, string roslynLanguage, string file, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            object host = GetRoslynHostServices();
            Type adhocType = FindLoadedType("Microsoft.CodeAnalysis.AdhocWorkspace");
            Type classifierType = FindLoadedType("Microsoft.CodeAnalysis.Classification.Classifier");
            Type textSpanType = FindLoadedType("Microsoft.CodeAnalysis.Text.TextSpan");
            Type metadataReferenceType = FindLoadedType("Microsoft.CodeAnalysis.MetadataReference");
            if (host == null || adhocType == null || classifierType == null || textSpanType == null || metadataReferenceType == null)
            {
                return null;
            }

            string[] references =
            {
                typeof(object).Assembly.Location,
                typeof(Uri).Assembly.Location,
                typeof(Enumerable).Assembly.Location
            };

            List<(int Start, int Length, string Classification)> raw;
            try
            {
                raw = await Task.Run(async () =>
                {
                    ConstructorInfo constructor = adhocType.GetConstructors()
                        .First(c => c.GetParameters().Length >= 1 && c.GetParameters()[0].ParameterType.IsInstanceOfType(host));
                    object workspace = constructor.Invoke(WithDefaults(constructor, host));
                    try
                    {
                        object project = adhocType.GetMethod("AddProject", new[] { typeof(string), typeof(string) })
                            .Invoke(workspace, new object[] { "ChatCodeBlock", roslynLanguage });

                        MethodInfo createFromFile = metadataReferenceType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                            .First(m => m.Name == "CreateFromFile" && m.GetParameters().Length >= 1 && m.GetParameters()[0].ParameterType == typeof(string));
                        foreach (string path in references.Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            object reference = createFromFile.Invoke(null, WithDefaults(createFromFile, path));
                            project = project.GetType().GetMethod("AddMetadataReference").Invoke(project, new[] { reference });
                        }

                        MethodInfo addDocument = project.GetType().GetMethods().First(m =>
                            m.Name == "AddDocument" && m.GetParameters().Length >= 2 &&
                            m.GetParameters()[0].ParameterType == typeof(string) && m.GetParameters()[1].ParameterType == typeof(string));
                        object document = addDocument.Invoke(project, WithDefaults(addDocument, "CodeBlock" + file, code));

                        MethodInfo classify = classifierType.GetMethods(BindingFlags.Public | BindingFlags.Static).First(m =>
                            m.Name == "GetClassifiedSpansAsync" && m.GetParameters().Length == 3 &&
                            m.GetParameters()[1].ParameterType == textSpanType && m.GetParameters()[2].ParameterType == typeof(CancellationToken));
                        var task = (Task)classify.Invoke(null, new[] { document, Activator.CreateInstance(textSpanType, 0, code.Length), cancellationToken });
                        await task.ConfigureAwait(false);

                        var list = new List<(int, int, string)>();
                        foreach (object item in (IEnumerable)task.GetType().GetProperty("Result").GetValue(task))
                        {
                            object textSpan = GetProperty(item, "TextSpan");
                            list.Add(((int)GetProperty(textSpan, "Start"), (int)GetProperty(textSpan, "Length"), (string)GetProperty(item, "ClassificationType")));
                        }

                        return list;
                    }
                    finally
                    {
                        (workspace as IDisposable)?.Dispose();
                    }
                }, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Roslyn classification failed: {(ex as TargetInvocationException)?.InnerException ?? ex}");
                return null;
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            var colored = new List<CodeHighlightSpan>();
            foreach ((int start, int length, string name) in raw)
            {
                // "static symbol" is an additive classification layered over the real one (method name ...).
                if (string.Equals(name, "static symbol", StringComparison.OrdinalIgnoreCase)) continue;
                AddColored(colored, start, length, _classificationRegistry.GetClassificationType(name));
            }

            return colored;
        }

        #endregion
    }
}
