using System;
using System.Collections.Generic;

namespace LTools.Features.CapturePro;

/// <summary>小型线程安全 LRU 缓存（排版计划 / 字形几何 / 投影几何共用；带命中计数）。</summary>
internal sealed class OcrLruCache<TKey, TValue> where TKey : notnull
{
    private readonly int _capacity;
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _map;
    private readonly LinkedList<Entry> _order = new();
    private readonly object _gate = new();

    public OcrLruCache(int capacity)
    {
        _capacity = Math.Max(1, capacity);
        _map = new Dictionary<TKey, LinkedListNode<Entry>>(_capacity);
    }

    private sealed class Entry
    {
        public Entry(TKey key, TValue value)
        {
            Key = key;
            Value = value;
        }

        public TKey Key { get; }
        public TValue Value { get; }
    }

    public int Capacity => _capacity;

    public int Count
    {
        get
        {
            lock (_gate) return _map.Count;
        }
    }

    public long Hits { get; private set; }

    public long Misses { get; private set; }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out LinkedListNode<Entry>? node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                Hits++;
                value = node.Value.Value;
                return true;
            }

            Misses++;
            value = default!;
            return false;
        }
    }

    public TValue GetOrAdd(TKey key, Func<TKey, TValue> factory)
    {
        if (TryGet(key, out TValue existing)) return existing;
        TValue created = factory(key);
        lock (_gate)
        {
            if (_map.TryGetValue(key, out LinkedListNode<Entry>? raced))
            {
                _order.Remove(raced);
                _order.AddFirst(raced);
                return raced.Value.Value;
            }

            var node = new LinkedListNode<Entry>(new Entry(key, created));
            _order.AddFirst(node);
            _map[key] = node;
            while (_map.Count > _capacity)
            {
                LinkedListNode<Entry> last = _order.Last!;
                _order.RemoveLast();
                _map.Remove(last.Value.Key);
            }
        }

        return created;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _map.Clear();
            _order.Clear();
            Hits = 0;
            Misses = 0;
        }
    }
}
