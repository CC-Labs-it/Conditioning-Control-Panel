namespace ConditioningControlPanel.Services
{
    /// <summary>When the Mod Creator may write its draft (ccp-bugs #1667). A draft still being offered (strip up, not
    /// restored or discarded) is never overwritten, and a form a failed restore left half filled is never saved.</summary>
    internal sealed class ModCreatorDraftGate
    {
        public bool Pending { get; private set; }
        public bool Broken { get; private set; }
        public bool Dirty { get; private set; }
        public bool ChangedSinceOpen { get; private set; }

        public void Offered() => Pending = true;
        public void Edited() { Dirty = true; ChangedSinceOpen = true; }
        public void Saved() => Dirty = false;
        public void SaveFailed() => Dirty = true;

        /// <summary>Restored or discarded: the offer is settled and saves resume.</summary>
        public void Settled() => Pending = false;

        /// <summary>A restore threw. The offer stays; if the form could not be put back, nothing is saved again.</summary>
        public void RestoreFailed(bool formPutBack) { Pending = true; if (!formPutBack) Broken = true; }

        public void Exported() { Dirty = false; ChangedSinceOpen = false; Pending = false; }

        public bool MaySave(bool closing) => !Pending && !Broken && (closing ? ChangedSinceOpen : Dirty);
    }

}
