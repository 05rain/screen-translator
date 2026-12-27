using System.Collections.Generic;

namespace ScreenTranslator.Core.Translation
{
    /// <summary>Small thread-safe LRU cache so auto mode never re-translates text that is still on screen.</summary>
    public sealed class TranslationCache
    {
        private readonly int _capacity;
        private readonly Dictionary<string, LinkedListNode<KeyValuePair<string, string>>> _map = new Dictionary<string, LinkedListNode<KeyValuePair<string, string>>>();
        private readonly LinkedList<KeyValuePair<string, string>> _order = new LinkedList<KeyValuePair<string, string>>();
        private readonly object _gate = new object();

        public TranslationCache(int capacity = 3000) { _capacity = capacity; }

        public static string Key(string engine, string from, string to, string text) => engine + "\u0001" + from + "\u0001" + to + "\u0001" + text;

        public bool TryGet(string key, out string value)
        {
            lock (_gate)
            {
                if (_map.TryGetValue(key, out var node))
                {
                    _order.Remove(node);
                    _order.AddFirst(node);
                    value = node.Value.Value;
                    return true;
                }
            }
            value = null;
            return false;
        }

        public void Set(string key, string value)
        {
            lock (_gate)
            {
                if (_map.TryGetValue(key, out var existing)) _order.Remove(existing);
                var node = new LinkedListNode<KeyValuePair<string, string>>(new KeyValuePair<string, string>(key, value));
                _order.AddFirst(node);
                _map[key] = node;
                while (_map.Count > _capacity)
                {
                    var last = _order.Last;
                    _order.RemoveLast();
                    _map.Remove(last.Value.Key);
                }
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _map.Clear();
                _order.Clear();
            }
        }
    }
}
