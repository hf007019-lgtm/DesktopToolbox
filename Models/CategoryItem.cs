using System.ComponentModel;
using System.Web.Script.Serialization;

namespace DesktopToolbox.Models
{
    /// <summary>
    /// 工具分类模型
    /// </summary>
    public class CategoryItem : INotifyPropertyChanged
    {
        private string _id;
        private string _name;
        private string _iconGlyph;
        private string _accentColor;
        private bool _isBuiltIn;
        private int _sortOrder;
        private int _toolCount;
        private bool _isSpecialFilter;

        public CategoryItem()
        {
            _id = string.Empty;
            _name = string.Empty;
            _iconGlyph = "\uE8F1";
            _accentColor = "#3B82F6";
        }

        public string Id
        {
            get { return _id; }
            set { _id = value; OnPropertyChanged("Id"); }
        }

        public string Name
        {
            get { return _name; }
            set { _name = value; OnPropertyChanged("Name"); }
        }

        public string IconGlyph
        {
            get { return _iconGlyph; }
            set { _iconGlyph = value; OnPropertyChanged("IconGlyph"); }
        }

        public string AccentColor
        {
            get { return _accentColor; }
            set { _accentColor = value; OnPropertyChanged("AccentColor"); }
        }

        public bool IsBuiltIn
        {
            get { return _isBuiltIn; }
            set { _isBuiltIn = value; OnPropertyChanged("IsBuiltIn"); }
        }

        public int SortOrder
        {
            get { return _sortOrder; }
            set { _sortOrder = value; OnPropertyChanged("SortOrder"); }
        }

        [ScriptIgnore]
        public int ToolCount
        {
            get { return _toolCount; }
            set { _toolCount = value; OnPropertyChanged("ToolCount"); }
        }

        /// <summary>
        /// 是否为特殊侧栏筛选器（如全部工具、我的收藏、最近使用）
        /// </summary>
        [ScriptIgnore]
        public bool IsSpecialFilter
        {
            get { return _isSpecialFilter; }
            set { _isSpecialFilter = value; OnPropertyChanged("IsSpecialFilter"); }
        }

        public override string ToString()
        {
            return _name ?? string.Empty;
        }

        public event PropertyChangedEventHandler PropertyChanged;

        protected void OnPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }
    }
}
