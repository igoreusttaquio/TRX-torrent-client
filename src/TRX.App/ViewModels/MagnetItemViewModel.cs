using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TRX.Core.Downloads;

namespace TRX.App.ViewModels;

/// <summary>Um link magnet esperando os metadados, mostrado como cartão no topo da lista.</summary>
public partial class MagnetItemViewModel(PendingMagnet magnet, Action<MagnetItemViewModel> cancel) : ViewModelBase
{
    public PendingMagnet Magnet { get; } = magnet;
    public string Name => Magnet.Link.Title;
    public string HashText => Magnet.Link.InfoHash.ToHex()[..12] + "…";
    public string SizeText => Magnet.Link.Size is { } size ? Format.Bytes(size) : "tamanho desconhecido";
    public string SourcesText
    {
        get
        {
            var trackers = Magnet.Link.Trackers.Count;
            return trackers == 0 ? "sem tracker · DHT" : $"{trackers} {(trackers == 1 ? "tracker" : "trackers")} · DHT";
        }
    }

    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial string PeersText { get; set; } = "";
    [ObservableProperty] public partial string ElapsedText { get; set; } = "";

    public void Refresh()
    {
        Status = Magnet.Status;
        var found = Magnet.PeersFound;
        PeersText = found == 0 ? "nenhum peer ainda"
            : $"{Format.Count(found)} {(found == 1 ? "peer" : "peers")} · {Format.Count(Magnet.PeersTried)} consultados";
        ElapsedText = Format.Duration(DateTimeOffset.UtcNow - Magnet.AddedAt);
    }

    [RelayCommand]
    private void Cancel() => cancel(this);
}
