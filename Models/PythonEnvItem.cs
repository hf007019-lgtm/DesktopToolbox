using System.ComponentModel;
using System.Web.Script.Serialization;

namespace DesktopToolbox.Models
{
    /// <summary>
    /// Python 解释器或虚拟环境配置
    /// </summary>
    public class PythonEnvItem : INotifyPropertyChanged
    {
        private string _id;
        private string _name;
        private string _executablePath;
        private string _version;
        private bool _isDefault;

        public PythonEnvItem()
        {
            _id = string.Empty;
            _name = string.Empty;
            _executablePath = string.Empty;
            _version = string.Empty;
        }

        public string Id
        {
            get { return _id; }
            set { _id = value; OnPropertyChanged("Id"); }
        }

        public string Name
        {
            get { return _name; }
            set { _name = value; OnPropertyChanged("Name"); OnPropertyChanged("DisplayText"); }
        }

        public string ExecutablePath
        {
            get { return _executablePath; }
            set { _executablePath = value; OnPropertyChanged("ExecutablePath"); OnPropertyChanged("DisplayText"); }
        }

        public string Version
        {
            get { return _version; }
            set { _version = value; OnPropertyChanged("Version"); OnPropertyChanged("DisplayText"); }
        }

        public bool IsDefault
        {
            get { return _isDefault; }
            set { _isDefault = value; OnPropertyChanged("IsDefault"); OnPropertyChanged("DisplayText"); }
        }

        [ScriptIgnore]
        public string DisplayText
        {
            get
            {
                string ver = string.IsNullOrEmpty(_version) ? "" : " (" + _version + ")";
                string defTag = _isDefault ? " [默认]" : "";
                return _name + ver + defTag;
            }
        }

        public override string ToString()
        {
            return DisplayText;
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
