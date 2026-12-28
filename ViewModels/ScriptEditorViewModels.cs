using CommunityToolkit.Mvvm.ComponentModel;
using NG_bear.core.Scripting;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;

namespace NG_bear.ViewModels
{
    /// <summary>
    /// 块参数编辑器：直接读写 ScriptNode / ScriptCondition 里的参数字典，
    /// 不另存一份值，避免界面和模型各改各的。
    /// </summary>
    public sealed class ScriptParameterViewModel : ObservableObject
    {
        private readonly ScriptParamSpec _spec;
        private readonly Func<string> _read;
        private readonly Action<string> _write;
        private readonly Func<string, string> _readKey;

        private ScriptParameterViewModel(ScriptParamSpec spec,
            Func<string> read, Action<string> write, Func<string, string> readKey)
        {
            _spec = spec;
            _read = read;
            _write = write;
            _readKey = readKey;
        }

        public static ScriptParameterViewModel ForNode(ScriptParamSpec spec, ScriptNode node)
            => new(spec, () => node.Get(spec.Key), value => node.Set(spec.Key, value), key => node.Get(key));

        public static ScriptParameterViewModel ForCondition(ScriptParamSpec spec, ScriptCondition condition)
            => new(spec, () => condition.Get(spec.Key), value => condition.Set(spec.Key, value), key => condition.Get(key));

        public string Label => _spec.Label;

        public string Hint => _spec.Hint;

        public ScriptParamKind Kind => _spec.Kind;

        public IReadOnlyList<ScriptChoice> Choices => _spec.Choices;

        public bool IsAdvanced => _spec.IsAdvanced;

        public bool IsVisible => _spec.IsVisibleFor(_readKey);

        public string Value
        {
            get => _read();
            set
            {
                if (Value == value) return;

                _write(value ?? "");
                OnPropertyChanged();
                OnPropertyChanged(nameof(RoiX));
                OnPropertyChanged(nameof(RoiY));
                OnPropertyChanged(nameof(RoiW));
                OnPropertyChanged(nameof(RoiH));
                OnPropertyChanged(nameof(RoiSummary));
                OnPropertyChanged(nameof(IsFullRoi));
                OnPropertyChanged(nameof(SecondsText));
            }
        }

        // ===== 时长（秒）：毫秒参数在界面按秒显示，存储仍是毫秒字符串 =====

        public string SecondsText
        {
            get
            {
                if (double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double ms))
                    return (ms / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);

                return Value;
            }
            set
            {
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
                    Value = (seconds * 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
            }
        }

        // ===== ROI 四个分量（存储仍是一个 "x,y,w,h" 字符串） =====

        public string RoiX { get => Component(0); set => SetComponent(0, value); }

        public string RoiY { get => Component(1); set => SetComponent(1, value); }

        public string RoiW { get => Component(2); set => SetComponent(2, value); }

        public string RoiH { get => Component(3); set => SetComponent(3, value); }

        /// <summary>ROI 的友好摘要：「整个游戏画面」或「已选择局部区域」。</summary>
        public string RoiSummary
        {
            get
            {
                ScriptRoi roi = ScriptRoi.Parse(Value, ScriptRoi.Full);
                return roi.IsFullFrame ? "整个游戏画面" : "已选择局部区域";
            }
        }

        public bool IsFullRoi
        {
            get
            {
                ScriptRoi roi = ScriptRoi.Parse(Value, ScriptRoi.Full);
                return roi.IsFullFrame;
            }
        }

        /// <summary>参数发生变化后，让界面重新算一次「这一行要不要显示」。</summary>
        public void RefreshVisibility() => OnPropertyChanged(nameof(IsVisible));

        private string Component(int index)
        {
            ScriptRoi roi = ScriptRoi.Parse(Value, ScriptRoi.Full);
            return index switch
            {
                0 => roi.X.ToString("0.###"),
                1 => roi.Y.ToString("0.###"),
                2 => roi.Width.ToString("0.###"),
                _ => roi.Height.ToString("0.###"),
            };
        }

        private void SetComponent(int index, string text)
        {
            ScriptRoi roi = ScriptRoi.Parse(Value, ScriptRoi.Full);

            if (!float.TryParse(text, out float number))
            {
                OnPropertyChanged(ComponentName(index));
                return;
            }

            var updated = index switch
            {
                0 => new ScriptRoi(number, roi.Y, roi.Width, roi.Height),
                1 => new ScriptRoi(roi.X, number, roi.Width, roi.Height),
                2 => new ScriptRoi(roi.X, roi.Y, number, roi.Height),
                _ => new ScriptRoi(roi.X, roi.Y, roi.Width, number),
            };

            _write(updated.ToString());
            OnPropertyChanged(nameof(RoiX));
            OnPropertyChanged(nameof(RoiY));
            OnPropertyChanged(nameof(RoiW));
            OnPropertyChanged(nameof(RoiH));
            OnPropertyChanged(nameof(RoiSummary));
            OnPropertyChanged(nameof(IsFullRoi));
        }

        private static string ComponentName(int index) => index switch
        {
            0 => nameof(RoiX),
            1 => nameof(RoiY),
            2 => nameof(RoiW),
            _ => nameof(RoiH),
        };
    }

    /// <summary>条件编辑：切换条件类型时整块替换模型里的条件对象。</summary>
    public sealed class ScriptConditionViewModel : ObservableObject
    {
        private readonly Action<ScriptCondition> _replace;
        private bool _isAdvancedExpanded;

        public ScriptConditionViewModel(ScriptCondition condition, Action<ScriptCondition> replace)
        {
            Model = condition;
            _replace = replace;
            Rebuild();
        }

        public ScriptCondition Model { get; private set; }

        /// <summary>全部参数（内部刷新可见性用）。</summary>
        public ObservableCollection<ScriptParameterViewModel> Parameters { get; } = new();

        public ObservableCollection<ScriptParameterViewModel> BasicParameters { get; } = new();

        public ObservableCollection<ScriptParameterViewModel> AdvancedParameters { get; } = new();

        public bool HasBasicParameters => BasicParameters.Count > 0;

        public bool HasAdvancedParameters => AdvancedParameters.Count > 0;

        public bool IsAdvancedExpanded
        {
            get => _isAdvancedExpanded;
            set => SetProperty(ref _isAdvancedExpanded, value);
        }

        public IReadOnlyList<ScriptChoice> Kinds { get; } = ScriptCatalog.Conditions
            .Select(c => new ScriptChoice(c.Kind, c.Title))
            .ToArray();

        public string Kind
        {
            get => Model.Kind;
            set
            {
                if (string.IsNullOrEmpty(value) || value == Model.Kind) return;

                ScriptCondition created = ScriptCatalog.CreateCondition(value);
                _replace(created);
                Model = created;

                Rebuild();
                OnPropertyChanged();
            }
        }

        private void Rebuild()
        {
            foreach (ScriptParameterViewModel parameter in Parameters)
                parameter.PropertyChanged -= OnParameterChanged;

            Parameters.Clear();
            BasicParameters.Clear();
            AdvancedParameters.Clear();

            ScriptConditionSpec? spec = ScriptCatalog.FindCondition(Model.Kind);
            if (spec == null) return;

            foreach (ScriptParamSpec parameterSpec in spec.Parameters)
            {
                var vm = ScriptParameterViewModel.ForCondition(parameterSpec, Model);
                vm.PropertyChanged += OnParameterChanged;
                Parameters.Add(vm);

                if (parameterSpec.IsAdvanced)
                    AdvancedParameters.Add(vm);
                else
                    BasicParameters.Add(vm);
            }

            OnPropertyChanged(nameof(HasBasicParameters));
            OnPropertyChanged(nameof(HasAdvancedParameters));
        }

        private void OnParameterChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(ScriptParameterViewModel.Value)) return;

            foreach (ScriptParameterViewModel parameter in Parameters)
                parameter.RefreshVisibility();

            ConditionChanged?.Invoke();
        }

        /// <summary>条件内容变化（父块据此刷新摘要）。</summary>
        public event Action? ConditionChanged;
    }

    /// <summary>一个块：标题 / 摘要 / 参数 / 子块列表。</summary>
    public sealed class ScriptBlockViewModel : ObservableObject
    {
        private bool _isExpanded = true;
        private bool _isAdvancedExpanded;

        public ScriptBlockViewModel(ScriptNode node, ScriptBlockListViewModel owner)
        {
            Node = node;
            Owner = owner;

            ScriptBlockSpec? spec = ScriptCatalog.FindBlock(node.Kind);
            Title = spec?.Title ?? node.Kind;
            Icon = spec?.Icon ?? "Code24";

            if (spec != null)
            {
                foreach (ScriptParamSpec parameterSpec in spec.Parameters)
                {
                    var vm = ScriptParameterViewModel.ForNode(parameterSpec, node);
                    vm.PropertyChanged += OnParameterChanged;
                    Parameters.Add(vm);

                    if (parameterSpec.IsAdvanced)
                        AdvancedParameters.Add(vm);
                    else
                        BasicParameters.Add(vm);
                }
            }

            if (spec?.HasChildren == true)
                Children = new ScriptBlockListViewModel("执行步骤", node.Children, true);

            if (spec?.HasElseChildren == true)
                ElseChildren = new ScriptBlockListViewModel("否则", node.ElseChildren, true);

            if (node.Condition != null)
            {
                Condition = new ScriptConditionViewModel(node.Condition, created => node.Condition = created);
                Condition.ConditionChanged += OnConditionChanged;
            }
        }

        public ScriptNode Node { get; }

        public ScriptBlockListViewModel Owner { get; }

        public string Title { get; }

        public string Icon { get; }

        public string Summary => ScriptCatalog.Describe(Node);

        /// <summary>全部参数（内部刷新可见性用）。</summary>
        public ObservableCollection<ScriptParameterViewModel> Parameters { get; } = new();

        public ObservableCollection<ScriptParameterViewModel> BasicParameters { get; } = new();

        public ObservableCollection<ScriptParameterViewModel> AdvancedParameters { get; } = new();

        public ScriptBlockListViewModel? Children { get; }

        public ScriptBlockListViewModel? ElseChildren { get; }

        public ScriptConditionViewModel? Condition { get; }

        public bool HasCondition => Condition != null;

        public bool HasChildren => Children != null;

        public bool HasElseChildren => ElseChildren != null;

        public bool HasBasicParameters => BasicParameters.Count > 0;

        public bool HasAdvancedParameters => AdvancedParameters.Count > 0;

        public bool IsExpanded
        {
            get => _isExpanded;
            set => SetProperty(ref _isExpanded, value);
        }

        public bool IsAdvancedExpanded
        {
            get => _isAdvancedExpanded;
            set => SetProperty(ref _isAdvancedExpanded, value);
        }

        public void RefreshSummary() => OnPropertyChanged(nameof(Summary));

        private void OnParameterChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(ScriptParameterViewModel.Value)) return;

            foreach (ScriptParameterViewModel parameter in Parameters)
                parameter.RefreshVisibility();

            RefreshSummary();
        }

        private void OnConditionChanged()
        {
            OnPropertyChanged(nameof(HasCondition));
            RefreshSummary();
        }
    }

    /// <summary>一层块列表（根 / 真分支 / 假分支 / 循环体），同步维护模型里的 List。</summary>
    public sealed class ScriptBlockListViewModel
    {
        private readonly List<ScriptNode> _model;

        public ScriptBlockListViewModel(string title, List<ScriptNode> model, bool showTitle)
        {
            Title = title;
            ShowTitle = showTitle;
            _model = model;

            foreach (ScriptNode node in model)
                Items.Add(new ScriptBlockViewModel(node, this));
        }

        public string Title { get; }

        public bool ShowTitle { get; }

        public ObservableCollection<ScriptBlockViewModel> Items { get; } = new();

        public ScriptBlockViewModel Add(string kind, int index = -1)
        {
            ScriptNode node = ScriptCatalog.CreateBlock(kind);

            if (index < 0 || index > _model.Count)
            {
                _model.Add(node);
                index = _model.Count - 1;
            }
            else
            {
                _model.Insert(index, node);
            }

            var vm = new ScriptBlockViewModel(node, this);
            Items.Insert(index, vm);
            return vm;
        }

        public void Remove(ScriptBlockViewModel block)
        {
            int index = Items.IndexOf(block);
            if (index < 0) return;

            Items.RemoveAt(index);
            _model.RemoveAt(index);
        }

        public bool Move(ScriptBlockViewModel block, int delta)
        {
            int index = Items.IndexOf(block);
            int target = index + delta;

            if (index < 0 || target < 0 || target >= Items.Count) return false;

            Items.Move(index, target);
            _model.RemoveAt(index);
            _model.Insert(target, block.Node);
            return true;
        }

        public int IndexOf(ScriptBlockViewModel block) => Items.IndexOf(block);
    }
}
