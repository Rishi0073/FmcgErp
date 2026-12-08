using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FmcgErp.Companion.ViewModels;

public enum MobileOrderStatus
{
    Draft,
    NeedsReview,
    ReadyToConfirm,
    Confirmed,
    Failed
}

public class OrderCardItemViewModel : INotifyPropertyChanged
{
    public long Id { get; set; } = DateTime.UtcNow.Ticks;
    public int Number { get; set; }
    
    private string _customerName = "Customer";
    public string CustomerName
    {
        get => _customerName;
        set => SetProperty(ref _customerName, value);
    }

    private string _customerPhone = "";
    public string CustomerPhone
    {
        get => _customerPhone;
        set => SetProperty(ref _customerPhone, value);
    }

    private string _rawText = "";
    public string RawText
    {
        get => _rawText;
        set => SetProperty(ref _rawText, value);
    }

    private MobileOrderStatus _status = MobileOrderStatus.Draft;
    public MobileOrderStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusColor));
            }
        }
    }

    private string _statusMessage = "";
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    private bool _isChecked;
    public bool IsChecked
    {
        get => _isChecked;
        set => SetProperty(ref _isChecked, value);
    }

    public ObservableCollection<OrderCardLineViewModel> Lines { get; } = new();

    public int ItemCount => Lines.Count;
    public decimal TotalAmount => Lines.Sum(l => l.Total);

    public string StatusText => Status switch
    {
        MobileOrderStatus.Draft => "Draft",
        MobileOrderStatus.NeedsReview => "Needs Review",
        MobileOrderStatus.ReadyToConfirm => "Ready",
        MobileOrderStatus.Confirmed => "Confirmed",
        MobileOrderStatus.Failed => "Failed",
        _ => "Draft"
    };

    public Color StatusColor => Status switch
    {
        MobileOrderStatus.Draft => Colors.Gray,
        MobileOrderStatus.NeedsReview => Colors.Orange,
        MobileOrderStatus.ReadyToConfirm => Colors.DodgerBlue,
        MobileOrderStatus.Confirmed => Colors.Green,
        MobileOrderStatus.Failed => Colors.Red,
        _ => Colors.Gray
    };

    public void NotifyTotalsChanged()
    {
        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(TotalAmount));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value)) return false;
        storage = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public class OrderCardLineViewModel : INotifyPropertyChanged
{
    private string _name = "";
    public string Name
    {
        get => _name;
        set { SetProperty(ref _name, value); OnPropertyChanged(nameof(Total)); }
    }

    private string _sourceText = "";
    public string SourceText
    {
        get => _sourceText;
        set => SetProperty(ref _sourceText, value);
    }

    private decimal _quantity = 1;
    public decimal Quantity
    {
        get => _quantity;
        set { SetProperty(ref _quantity, value); OnPropertyChanged(nameof(Total)); }
    }

    private decimal _price;
    public decimal Price
    {
        get => _price;
        set { SetProperty(ref _price, value); OnPropertyChanged(nameof(Total)); }
    }

    private string _barcode = "";
    public string Barcode
    {
        get => _barcode;
        set => SetProperty(ref _barcode, value);
    }

    private bool _lowConfidence;
    public bool LowConfidence
    {
        get => _lowConfidence;
        set
        {
            if (SetProperty(ref _lowConfidence, value))
            {
                OnPropertyChanged(nameof(BadgeColor));
                OnPropertyChanged(nameof(ConfidenceText));
            }
        }
    }

    public decimal Total => Quantity * Price;

    public string ConfidenceText => LowConfidence ? "⚠ Check" : "✓ Match";
    public Color BadgeColor => LowConfidence ? Colors.OrangeRed : Colors.DarkGreen;

    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value)) return false;
        storage = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
