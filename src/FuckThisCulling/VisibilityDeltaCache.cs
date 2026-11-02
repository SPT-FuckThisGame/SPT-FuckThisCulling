using System;

namespace FuckThisCulling
{
    // Packed canonical state and consumer-action deltas. No packet storage is mutated.
    internal sealed partial class VisibilityDeltaCache
    {
        private const uint StateMask = 0x03030303u;
        private const uint LaneMask = 0x01010101u;
        private readonly int count;
        private readonly uint[] previousWords;
        private readonly uint[] forcedWordBits, dirtyWordBits;
        private uint[] gpuRepairs, previousGpuRepairs;
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct WordMetadata
        {
            // Ten uints, 40-byte stride. Category k occupies bit k in each byte.
            // Follow marks PC-follow lanes; FollowAction is the last emitted "uncertain/outside while unowned" bit.
            // Behind marks lanes whose behind/margin reason transitions are reported (see SetBehind).
            internal uint Eligible, Owned, Action, Forced, Tiny, Kinds, Counted, Follow, FollowAction, Behind;
        }
        private readonly WordMetadata[] wordMetadata;
        private readonly uint lastWordMask;
        private int forcedWordCount;
        private bool initialized, actionFiltering;

        internal readonly int[] ChangedIndices;
        internal readonly byte[] PreviousStates, CurrentStates;
        internal readonly int[] FrustumCounts = new int[3];
        internal int ChangedCount { get; private set; }
        internal int RawChangedCount { get; private set; }
        internal int ExaminedWords { get; private set; }
        internal int ScannedWords { get; private set; }
        internal int LastScanMode { get; private set; }
        internal int LastForcedWords { get; private set; }
        internal int PackedWordCapacity=>previousWords.Length;

        internal VisibilityDeltaCache(int count)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            this.count = count;
            int words = count / 4 + (count % 4 == 0 ? 0 : 1);
            previousWords = new uint[words];wordMetadata = new WordMetadata[words];
            forcedWordBits=new uint[(words+31)/32];gpuRepairs=new uint[forcedWordBits.Length];previousGpuRepairs=new uint[forcedWordBits.Length];
            dirtyWordBits=new uint[forcedWordBits.Length];
            int tail = count & 3;
            lastWordMask = tail == 0 ? StateMask : StateMask & ((1u << (tail * 8)) - 1u);
            ChangedIndices = new int[count]; PreviousStates = new byte[count]; CurrentStates = new byte[count];
        }

        internal void EnableActionFiltering() { actionFiltering = true; }

        internal void Configure(int index, byte kind, bool eligible)
        {
            if (index < 0 || index >= count) return;
            if (kind >= 3) eligible = false;
            int word = index / 4; uint bit = 1u << ((index & 3) * 8);
            ref var metadata=ref wordMetadata[word];
            uint kinds=eligible?bit<<kind:0u;
            bool same=((metadata.Eligible&bit)!=0)==eligible&&(metadata.Kinds&(bit*7u))==kinds;
            if (same) return;
            ClearTinyHoleLane(word,bit);
            RemoveCount(word, bit);
            metadata.Eligible&=~bit;metadata.Kinds=(metadata.Kinds&~(bit*7u))|kinds;
            if(eligible)metadata.Eligible|=bit;
            Force(word, bit * 3u);
        }

        // Marks lanes whose unowned uncertain/outside state is a consumer action (PC detail hand-back).
        // The flag only adds follow transitions to ChangedIndices; ordinary action mapping is unchanged.
        internal void SetFollow(int index, bool follow)
        {
            if (index < 0 || index >= count) return;
            int word = index / 4, shift = (index & 3) * 8; uint bit = 1u << shift;
            ref var metadata=ref wordMetadata[word];
            if (((metadata.Follow & bit) != 0) == follow) return;
            if (follow) metadata.Follow |= bit; else metadata.Follow &= ~bit;
            if (IsWordInitialized(word)) Force(word, bit * 3u);
        }

        // Behind lanes: static hide candidates plus any lane that may currently be behind-hidden. The flag only adds
        // behind/margin/hold reason transitions to ChangedIndices; ordinary action mapping is unchanged.
        internal void SetBehind(int index, bool behind)
        {
            if (index < 0 || index >= count) return;
            int word = index / 4; uint bit = 1u << ((index & 3) * 8);
            ref var metadata=ref wordMetadata[word];
            if (((metadata.Behind & bit) != 0) == behind) return;
            if (behind) metadata.Behind |= bit; else metadata.Behind &= ~bit;
            if (IsWordInitialized(word)) Force(word, bit * 3u);
        }

        // Tracking folds two extra bits per lane into the cached word: bit2 behind-hold (reasons 48..56), bit3 behind-far (48..55).
        // With tracking off the cached word and every scan are exactly the state-only form. Callers re-flag lanes through SetBehind
        // after enabling, which forces one revisit of each so words the GPU change mask would not list are still resynchronized.
        internal void SetBehindTracking(bool enabled) { behindTracking = enabled; }
        internal bool IsBehindHold(int index)
        {
            if (!behindTracking || index < 0 || index >= count || !IsWordInitialized(index / 4)) return false;
            return ((previousWords[index / 4] >> ((index & 3) * 8 + 2)) & 1u) != 0;
        }
        internal bool IsBehindFar(int index)
        {
            if (!behindTracking || index < 0 || index >= count || !IsWordInitialized(index / 4)) return false;
            return ((previousWords[index / 4] >> ((index & 3) * 8 + 3)) & 1u) != 0;
        }

        private bool behindTracking;
        private static uint Wide(uint mask) { uint lane = mask & LaneMask; return mask | (lane << 2) | (lane << 3); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private uint Fold(uint raw)
        {
            uint value = raw & StateMask;
            if (!behindTracking) return value;
            // State 3 with reason 110xxx (48..55, far) or 111000 (56, within the radius).
            uint outside = raw & (raw >> 1) & LaneMask;
            uint top = (raw >> 7) & (raw >> 6) & outside;
            uint far = top & ~(raw >> 5) & LaneMask;
            uint near = top & (raw >> 5) & ~((raw >> 4) | (raw >> 3) | (raw >> 2)) & LaneMask;
            return value | (far << 3) | ((far | near) << 2);
        }

        internal void SetOwned(int index, bool owned)
        {
            if (index < 0 || index >= count) return;
            int word = index / 4, shift = (index & 3) * 8; uint bit = 1u << shift;
            ref var metadata=ref wordMetadata[word];
            if (((metadata.Owned & bit) != 0) == owned) return;
            if (owned) metadata.Owned |= bit; else metadata.Owned &= ~bit;
            // Ownership changes the mapping only for outside-frustum state.
            if (IsWordInitialized(word) && (((previousWords[word] >> shift) & 3u) == 3u || (metadata.Follow & bit) != 0 && ((previousWords[word] >> shift) & 2u) != 0)) Force(word, bit * 3u);
        }

        internal byte GetRawState(int index)
        {
            if (index < 0 || index >= count || !IsWordInitialized(index / 4)) return 255;
            return (byte)((previousWords[index / 4] >> ((index & 3) * 8)) & 3u);
        }

        internal unsafe void Update(uint[] packed, int offset = 4)
        {
            // Validate all bounds before pinning, including empty buffers and arbitrary offsets.
            if (packed == null) throw new ArgumentNullException(nameof(packed));
            if (offset < 0 || offset > packed.Length) throw new ArgumentOutOfRangeException(nameof(offset));
            int words = previousWords.Length;
            bool observeTiny=tinyHoleFiltering;
            LastRepairWords=0;
            LastForcedWords=forcedWordCount;
            LastScanMode=initialized&&forcedWordCount==0?0:1;
            if (words > packed.Length - offset) throw new ArgumentException("Packed visibility buffer is too short.", nameof(packed));
            ChangedCount = RawChangedCount = ExaminedWords = 0;
            ScannedWords = words;
            if (words == 0) { initialized = true; return; }
            if (initialized)
            {
                // Only bitmap-marked blocks need force array loads. Keep
                // ordinary blocks on the unrolled compare path even while stationary.
                bool special=forcedWordCount!=0;
                fixed (uint* packetBase = packed)
                fixed (uint* previous = previousWords)
                {
                    uint* packet = packetBase + offset;
                    int word = 0, full = words - 1;
                    for (; word + 3 < full; word += 4)
                    {
                        uint ra=packet[word],rb=packet[word+1],rc=packet[word+2],rd=packet[word+3];
                        uint a=Fold(ra),b=Fold(rb),c=Fold(rc),d=Fold(rd);
                        if(special&&((forcedWordBits[word/32]>>(word&31))&15u)!=0)
                        {
                            ScanWord(word,ra,StateMask,observeTiny);ScanWord(word+1,rb,StateMask,observeTiny);
                            ScanWord(word+2,rc,StateMask,observeTiny);ScanWord(word+3,rd,StateMask,observeTiny);
                            continue;
                        }
                        // Bit7 shortlists reasons32-63, not just tiny-hole claims.
                        // Only exact reason33/state1 starts history; other high-bit
                        // reasons must still revisit active history to reset it.
                        if(observeTiny&&((ra|rb|rc|rd)&0x80808080u)!=0)
                        {
                            if(a!=previous[word]||NeedsTinyHoleObservation(word,ra))ProcessWord(word,a,0,ra);
                            if(b!=previous[word+1]||NeedsTinyHoleObservation(word+1,rb))ProcessWord(word+1,b,0,rb);
                            if(c!=previous[word+2]||NeedsTinyHoleObservation(word+2,rc))ProcessWord(word+2,c,0,rc);
                            if(d!=previous[word+3]||NeedsTinyHoleObservation(word+3,rd))ProcessWord(word+3,d,0,rd);
                        }
                        else
                        {
                            if(a!=previous[word])ProcessWord(word,a,0,ra);
                            if(b!=previous[word+1])ProcessWord(word+1,b,0,rb);
                            if(c!=previous[word+2])ProcessWord(word+2,c,0,rc);
                            if(d!=previous[word+3])ProcessWord(word+3,d,0,rd);
                        }
                    }
                    for (; word < full; word++) ScanWord(word,packet[word],StateMask,observeTiny);
                    ScanWord(full,packet[full],lastWordMask,observeTiny);
                }
            }
            else
            {
                for (int word = 0; word < words; word++)
                    ScanWord(word,packed[offset+word],word==words-1?lastWordMask:StateMask,observeTiny);
            }
            initialized = true;
        }
        private bool NeedsTinyHoleObservation(int word,uint raw)
        {
            if((raw&0x80808080u)==0)return false;
            ref var metadata=ref wordMetadata[word];
            if((metadata.Tiny&StateMask)!=0)return true;
            uint diff=raw^0x85858585u;
            uint equal=~(((diff&0x7F7F7F7Fu)+0x7F7F7F7Fu)|diff|0x7F7F7F7Fu);
            return ((equal>>7)&metadata.Eligible&metadata.Kinds&LaneMask)!=0;
        }

        private void ScanWord(int word,uint raw,uint mask,bool observeTiny)
        {
            uint current=Fold(raw)&Wide(mask);
            uint bit=1u<<(word&31);int group=word/32;
            ref var metadata=ref wordMetadata[word];
            uint forced=0;
            if((forcedWordBits[group]&bit)!=0){forced=metadata.Forced;ConsumeForce(word);}
            if(!IsWordInitialized(word)||current!=previousWords[word]||forced!=0||(observeTiny&&NeedsTinyHoleObservation(word,raw)))
                ProcessWord(word,current,forced,raw);
        }

        private void ProcessWord(int word, uint current, uint forced,uint raw)
        {
            ref var metadata=ref wordMetadata[word];
            if(tinyHoleFiltering)current=FilterTinyHoleWord(word,current,raw);
            uint previous = previousWords[word];bool wasInitialized=IsWordInitialized(word);
            // Configure/Invalidate force count changes; SetOwned forces raw3,
            // the only state whose action mapping depends on ownership.
            ExaminedWords++;
            if(wasInitialized&&forced==0&&current==previous)return;
            uint valid = (word == previousWords.Length - 1 ? lastWordMask : StateMask) & LaneMask;
            uint difference = wasInitialized ? current ^ previous : valid * 3u;
            uint rawChanges = (difference | (difference >> 1) | forced) & valid;
            RawChangedCount += CountLanes(actionFiltering ? rawChanges & metadata.Eligible : rawChanges);
            var metrics=Plugin.ActiveRuntimeMeasurement;
            if(metrics!=null&&wasInitialized)metrics.Add(RuntimeMetrics.Counter.CanonicalStateTransitions,CountLanes((difference|(difference>>1))&valid&(actionFiltering?metadata.Eligible:LaneMask)));
            previousWords[word] = current;MarkWordInitialized(word);
            uint inFrustum = ~(current & (current >> 1)) & metadata.Eligible & valid;
            uint next=(inFrustum*7u)&metadata.Kinds,old=metadata.Counted;
            uint added=next&~old,removed=old&~next;
            for(int k=0;k<3;k++)
                FrustumCounts[k]+=CountLanes((added>>k)&LaneMask)-CountLanes((removed>>k)&LaneMask);
            metadata.Counted=next;
            // Raw 1 always requests hiding; raw 3 does so only while owned.
            uint actions = current & ~(current >> 1) & LaneMask;
            actions |= current & (current >> 1) & metadata.Owned & LaneMask;
            // Follow lanes additionally report unowned uncertain (2) / outside (3) transitions.
            uint follows = (current >> 1) & LaneMask & metadata.Follow & ~metadata.Owned;
            uint behindChanges=0;
            if(behindTracking)
            {
                // Reason-only transitions between margin/behind-far/behind-hold surface for flagged lanes, regardless of ownership filtering.
                uint behindDifference=wasInitialized?current^previous:uint.MaxValue;
                behindChanges=((behindDifference>>2)|(behindDifference>>3))&LaneMask&metadata.Behind&valid;
            }
            // A reset retains ownership, so every eligible first observation must
            // reach the consumer before action deltas can suppress zero actions.
            uint changes = actionFiltering ? (wasInitialized ? (actions ^ metadata.Action) | (follows ^ metadata.FollowAction) | forced | behindChanges : valid) & metadata.Eligible & valid : rawChanges | behindChanges;
            metadata.Action = actions;metadata.FollowAction = follows;
            // Frustum-only raw changes finish above without visiting entries.
            if (changes == 0) return;
            int first = word * 4;
            for (int lane = 0; lane < 4; lane++)
            {
                int shift = lane * 8; uint bit = 1u << shift;
                if ((changes & bit) == 0) continue;
                int change = ChangedCount++;
                ChangedIndices[change] = first + lane;
                PreviousStates[change] = wasInitialized && (forced & bit) == 0 ? (byte)((previous >> shift) & 3u) : (byte)255;
                CurrentStates[change] = (byte)((current >> shift) & 3u);
            }
        }

        private static int CountLanes(uint bits) { return (int)((bits * 0x01010101u) >> 24); }
        private void Force(int word, uint bits)
        {
            ref var metadata=ref wordMetadata[word];
            if (metadata.Forced == 0){forcedWordCount++;forcedWordBits[word/32]|=1u<<(word&31);}
            metadata.Forced |= bits;
        }
        private void RemoveCount(int word, uint bit)
        {
            ref var metadata=ref wordMetadata[word];uint counted=metadata.Counted;
            for(int k=0;k<3;k++)if((counted&(bit<<k))!=0)FrustumCounts[k]--;
            metadata.Counted=counted&~(bit*7u);
        }
        private void ConsumeForce(int word)
        {ref var metadata=ref wordMetadata[word];metadata.Forced=0;forcedWordCount--;forcedWordBits[word/32]&=~(1u<<(word&31));}
        internal void MarkGpuRepair(int index)
        {if(index>=0&&index<count){int word=index/4;gpuRepairs[word/32]|=1u<<(word&31);}}
        internal void AdvanceGpuRepairs()
        {var old=previousGpuRepairs;previousGpuRepairs=gpuRepairs;gpuRepairs=old;Array.Clear(gpuRepairs,0,gpuRepairs.Length);}
        private void ClearCounts()
        {
            Array.Clear(FrustumCounts, 0, FrustumCounts.Length);
            for(int word=0;word<wordMetadata.Length;word++){ref var metadata=ref wordMetadata[word];metadata.Counted=0;}
        }
        internal void PrimeOutside()
        {
            for (int i = 0; i < previousWords.Length; i++)
            {
                previousWords[i] = i == previousWords.Length - 1 ? lastWordMask : StateMask;
                ref var metadata=ref wordMetadata[i];metadata.Action=metadata.Owned;metadata.FollowAction=metadata.Follow&~metadata.Owned&LaneMask;
                metadata.Forced=0;
            }
            forcedWordCount = 0; ClearCounts(); initialized = true;
            ClearSparseMetadata();
            ChangedCount = RawChangedCount = ExaminedWords = ScannedWords = 0;
        }
        internal void Reset()
        {
            initialized = false; ChangedCount = RawChangedCount = ExaminedWords = ScannedWords = 0;
            ResetRangeInitialization();
            for(int word=0;word<wordMetadata.Length;word++)
            {
                ref var metadata=ref wordMetadata[word];metadata.Forced=metadata.Action=metadata.FollowAction=0;
            }
            forcedWordCount = 0; ClearCounts();
            ClearSparseMetadata();
        }
        internal void Invalidate(int index)
        {
            if (index < 0 || index >= count) return;
            int word = index / 4; uint bit = 1u << ((index & 3) * 8);
            ClearTinyHoleLane(word,bit);RemoveCount(word, bit); Force(word, bit * 3u);
        }
        void ClearSparseMetadata()
        {Array.Clear(forcedWordBits,0,forcedWordBits.Length);Array.Clear(gpuRepairs,0,gpuRepairs.Length);Array.Clear(previousGpuRepairs,0,previousGpuRepairs.Length);ResetTinyHoleHistory(false);}
    }
}

