#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace TSqlJump.Diagram
{
    /// <summary>Bütün tabloların paylaştığı, kullanıcının değiştirdiği tercihler.</summary>
    public sealed class DiagramOptions
    {
        private bool reviewBeforeSave = true;
        private bool zebra;
        private double textScale = 1;

        /// <summary>Gridlerde seçilebilen yazı boyutları; 1 normal boyuttur.</summary>
        public static IReadOnlyList<double> TextScales { get; } = new[] { 1, 1.1, 1.25, 1.4, 1.5 };

        /// <summary>Kaydetmeden önce UPDATE'ler gösterilsin mi?</summary>
        public bool ReviewBeforeSave { get => reviewBeforeSave; set => Set(ref reviewBeforeSave, value); }

        /// <summary>Satırlar bir açık bir koyu görünsün mü?</summary>
        public bool Zebra { get => zebra; set => Set(ref zebra, value); }

        /// <summary>Grid ve kolon başlığı yazısının büyüklüğü. Listede olmayan değer normal boyut sayılır.</summary>
        public double TextScale { get => textScale; set => Set(ref textScale, TextScales.Contains(value) ? value : 1); }

        public event EventHandler Changed;

        private void Set<T>(ref T field, T value)
        {
            if (Equals(field, value)) return;
            field = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
