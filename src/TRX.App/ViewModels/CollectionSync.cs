using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace TRX.App.ViewModels;

public static class CollectionSync
{
    /// <summary>
    /// Deixa a coleção igual a <paramref name="desired"/> movendo, inserindo e tirando itens,
    /// sem recriar os que continuam: a lista na tela não pisca a cada atualização.
    /// </summary>
    public static void SyncTo<T>(this ObservableCollection<T> collection, IReadOnlyList<T> desired) where T : class
    {
        var wanted = new HashSet<T>(desired, ReferenceEqualityComparer.Instance);
        for (var i = collection.Count - 1; i >= 0; i--)
            if (!wanted.Contains(collection[i]))
                collection.RemoveAt(i);

        for (var i = 0; i < desired.Count; i++)
        {
            var item = desired[i];
            var current = collection.IndexOf(item);
            if (current < 0)
                collection.Insert(i, item);
            else if (current != i)
                collection.Move(current, i);
        }
    }
}
