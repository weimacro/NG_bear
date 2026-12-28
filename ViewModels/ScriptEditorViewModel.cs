using CommunityToolkit.Mvvm.ComponentModel;
using NG_bear.core.Logging;
using NG_bear.core.Scripting;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace NG_bear.ViewModels
{
    /// <summary>脚本列表里的一行。</summary>
    public sealed class ScriptListItem : ObservableObject
    {
        public ScriptListItem(ScriptDocument document) => Document = document;

        public ScriptDocument Document { get; }

        public string Name
        {
            get => Document.Name;
            set
            {
                if (Document.Name == value) return;

                Document.Name = string.IsNullOrWhiteSpace(value) ? "未命名脚本" : value.Trim();
                OnPropertyChanged();
                OnPropertyChanged(nameof(Summary));
            }
        }

        public string Summary
        {
            get
            {
                string updated = string.IsNullOrWhiteSpace(Document.UpdatedAt) ? "未保存" : Document.UpdatedAt;
                return $"{Document.CountBlocks()} 个块 · {updated}";
            }
        }

        public void RefreshSummary()
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(Summary));
        }
    }

    /// <summary>流程概览里的一行（只读，用于主窗口展示，不参与编辑）。</summary>
    public sealed class ScriptOutlineItem
    {
        public ScriptOutlineItem(int depth, string title, string summary)
        {
            Depth = depth;
            Title = title;
            Summary = summary;
        }

        public int Depth { get; }

        public string Title { get; }

        public string Summary { get; }

        public System.Windows.Thickness Indent => new(Depth * 16, 0, 0, 0);
    }

    /// <summary>
    /// 脚本页的数据管家：脚本列表、当前编辑的块树、运行状态。
    /// 所有写盘都走 ScriptStore，块树只在这里创建一次（ItemsControl 递归绑定它）。
    /// </summary>
    public sealed class ScriptEditorViewModel : ObservableObject
    {
        private readonly ScriptStore _store;
        private readonly ScriptRunner _runner;
        private readonly ScriptTemplateLibrary _templates;
        private readonly ILogService _log;

        private ScriptListItem? _selected;
        private ScriptBlockListViewModel? _root;
        private bool _suppressSaveOnSwitch;

        public ScriptEditorViewModel(
            ScriptStore store,
            ScriptRunner runner,
            ScriptTemplateLibrary templates,
            ILogService log)
        {
            _store = store;
            _runner = runner;
            _templates = templates;
            _log = log;

            _runner.StateChanged += OnRunnerStateChanged;
        }

        /// <summary>运行状态变化（后台线程触发，界面自行切 UI 线程）。</summary>
        public event Action? RunnerStateChanged;

        public ObservableCollection<ScriptListItem> Scripts { get; } = new();

        public ObservableCollection<string> TemplateOptions { get; } = new();

        /// <summary>主窗口只读流程概览。</summary>
        public ObservableCollection<ScriptOutlineItem> Outline { get; } = new();

        public ScriptListItem? Selected
        {
            get => _selected;
            set
            {
                if (ReferenceEquals(_selected, value)) return;

                // 切换前先落盘，避免用户改完直接点别的脚本丢掉修改
                if (_selected != null && !_suppressSaveOnSwitch) SaveCurrent();

                SetProperty(ref _selected, value);
                LoadBlocks();
            }
        }

        public ScriptBlockListViewModel? Root
        {
            get => _root;
            private set => SetProperty(ref _root, value);
        }

        public string ScriptName
        {
            get => _selected?.Name ?? "";
            set
            {
                if (_selected == null) return;
                _selected.Name = value;
                OnPropertyChanged();
            }
        }

        public string ScriptDescription
        {
            get => _selected?.Document.Description ?? "";
            set
            {
                if (_selected == null) return;
                _selected.Document.Description = value ?? "";
                OnPropertyChanged();
            }
        }

        public bool HasSelection => _selected != null;

        public bool NoSelection => _selected == null;

        public string ScriptSummary => _selected?.Summary ?? "";

        public bool IsRunning => _runner.IsRunning;

        public string RunningScriptName => _runner.CurrentScriptName;

        public string StatusText => _runner.StatusText;

        /// <summary>「从示例创建」的候选示例列表。</summary>
        public IReadOnlyList<ScriptSampleDefinition> Samples => ScriptSample.List();

        /// <summary>读取脚本目录并选中第一份。</summary>
        public void Reload(string? selectName = null)
        {
            string? keep = selectName ?? _selected?.Name;

            _suppressSaveOnSwitch = true;
            Scripts.Clear();

            foreach (ScriptDocument document in _store.LoadAll().OrderBy(d => d.Name, StringComparer.CurrentCulture))
                Scripts.Add(new ScriptListItem(document));

            ScriptListItem? target = Scripts.FirstOrDefault(s => s.Name == keep) ?? Scripts.FirstOrDefault();

            _selected = target;
            OnPropertyChanged(nameof(Selected));
            LoadBlocks();

            _suppressSaveOnSwitch = false;
        }

        /// <summary>新建一份空脚本并立即落盘，保证列表与磁盘一致。</summary>
        public ScriptListItem CreateScript()
        {
            string name = UniqueName("新脚本");
            ScriptDocument document = ScriptStore.CreateEmpty(name);
            document.Blocks.Add(ScriptCatalog.CreateBlock(ScriptCatalog.Wait));

            if (!_store.Save(document, out string? error))
            {
                _log.Error("脚本", $"新建脚本失败：{error}");
            }

            SaveCurrent();

            var item = new ScriptListItem(document);
            Scripts.Add(item);
            Selected = item;
            return item;
        }

        public bool DeleteSelected()
        {
            if (_selected == null) return false;

            if (_runner.IsRunning && string.Equals(_runner.CurrentScriptName, _selected.Name, StringComparison.Ordinal))
            {
                _log.Warning("脚本", "脚本正在运行，先停止再删除");
                return false;
            }

            if (!_store.Delete(_selected.Document, out string? error))
            {
                _log.Error("脚本", $"删除脚本失败：{error}");
                return false;
            }

            int index = Scripts.IndexOf(_selected);
            _suppressSaveOnSwitch = true;
            Scripts.Remove(_selected);
            _suppressSaveOnSwitch = false;

            _selected = null;
            Selected = Scripts.Count > 0 ? Scripts[Math.Clamp(index, 0, Scripts.Count - 1)] : null;

            return true;
        }

        public bool SaveCurrent()
        {
            if (_selected == null) return false;

            if (!_store.Save(_selected.Document, out string? error))
            {
                _log.Error("脚本", $"保存脚本失败：{error}");
                return false;
            }

            _selected.RefreshSummary();
            _log.Detail("脚本", $"已保存「{_selected.Name}」");
            return true;
        }

        /// <summary>从示例创建一份新的用户脚本（每次生成新的 Id，名称冲突自动加序号）。</summary>
        public ScriptListItem CreateFromSample(ScriptSampleDefinition sample)
        {
            ScriptDocument document = sample.Factory();
            document.Id = Guid.NewGuid().ToString("N");
            document.Name = UniqueSampleName(document.Name);
            document.UpdatedAt = "";

            if (!_store.Save(document, out string? error))
            {
                _log.Error("脚本", $"从示例创建脚本失败：{error}");
            }

            var item = new ScriptListItem(document);
            Scripts.Add(item);
            Selected = item;
            return item;
        }

        public bool Start(IntPtr hwnd)
        {
            if (_selected == null) return false;

            SaveCurrent();

            if (!_runner.Start(_selected.Document, hwnd)) return false;

            RaiseRunState();
            return true;
        }

        public void Stop() => _runner.Stop();

        /// <summary>保存用户从游戏画面截取的目标图案，返回脚本里要存的相对路径 Key。</summary>
        public string? SaveUserTemplate(string name, byte[] pngBytes, out string? error)
            => _templates.SaveUserTemplate(name, pngBytes, out error);

        public void RefreshTemplates()
        {
            TemplateOptions.Clear();

            foreach (string key in _templates.ListAll())
                TemplateOptions.Add(key);

            // 脚本里引用但磁盘上暂时找不到的模板也放进列表，
            // 否则下拉框选不中当前值，会把参数悄悄清空
            if (_selected == null) return;

            foreach (string template in CollectTemplates(_selected.Document.Blocks))
            {
                if (!string.IsNullOrWhiteSpace(template) && !TemplateOptions.Contains(template))
                    TemplateOptions.Add(template);
            }
        }

        private static IEnumerable<string> CollectTemplates(List<ScriptNode> nodes)
        {
            foreach (ScriptNode node in nodes)
            {
                if (node.Kind == ScriptCatalog.Locate)
                    yield return node.Get("template");

                if (node.Condition?.Kind == ScriptCatalog.TemplateCondition)
                    yield return node.Condition.Get("template");

                foreach (string template in CollectTemplates(node.Children)) yield return template;
                foreach (string template in CollectTemplates(node.ElseChildren)) yield return template;
            }
        }

        private void LoadBlocks()
        {
            Root = _selected == null
                ? null
                : new ScriptBlockListViewModel("执行步骤", _selected.Document.Blocks, showTitle: false);

            Outline.Clear();
            if (_selected != null) BuildOutline(_selected.Document.Blocks, 0);

            OnPropertyChanged(nameof(ScriptName));
            OnPropertyChanged(nameof(ScriptDescription));
            OnPropertyChanged(nameof(ScriptSummary));
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(NoSelection));

            RefreshTemplates();
        }

        /// <summary>编辑窗口关闭后刷新主窗口的概览（块结构可能已经变了）。</summary>
        public void RebuildView()
        {
            LoadBlocks();
            _selected?.RefreshSummary();
        }

        private void BuildOutline(List<ScriptNode> nodes, int depth)
        {
            foreach (ScriptNode node in nodes)
            {
                Outline.Add(new ScriptOutlineItem(depth, ScriptCatalog.BlockTitle(node.Kind), ScriptCatalog.Describe(node)));

                BuildOutline(node.Children, depth + 1);

                if (node.ElseChildren.Count > 0)
                {
                    Outline.Add(new ScriptOutlineItem(depth + 1, "否则", ""));
                    BuildOutline(node.ElseChildren, depth + 2);
                }
            }
        }

        private string UniqueName(string prefix)
        {
            for (int index = 1; index < 1000; index++)
            {
                string candidate = $"{prefix}{index}";
                if (Scripts.All(s => !string.Equals(s.Name, candidate, StringComparison.Ordinal)))
                    return candidate;
            }

            return prefix + Guid.NewGuid().ToString("N")[..4];
        }

        private string UniqueSampleName(string baseName)
        {
            if (Scripts.All(s => !string.Equals(s.Name, baseName, StringComparison.Ordinal)))
                return baseName;

            for (int index = 2; index < 1000; index++)
            {
                string candidate = $"{baseName} ({index})";
                if (Scripts.All(s => !string.Equals(s.Name, candidate, StringComparison.Ordinal)))
                    return candidate;
            }

            return baseName + Guid.NewGuid().ToString("N")[..4];
        }

        private void OnRunnerStateChanged()
        {
            RaiseRunState();
        }

        private void RaiseRunState()
        {
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(RunningScriptName));
            RunnerStateChanged?.Invoke();
        }
    }
}
