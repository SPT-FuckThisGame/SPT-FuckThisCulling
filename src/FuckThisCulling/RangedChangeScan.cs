using System;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityDeltaCache
    {
        // Allocated only by a partial initial decode. The ordinary full path keeps
        // its single initialized flag and never pays for a registry bitmap walk.
        uint[] initializedWordBits;
        int initializedWordCount;
        bool IsWordInitialized(int word)=>initialized||(initializedWordBits!=null&&(initializedWordBits[word/32]&(1u<<(word&31)))!=0);
        void MarkWordInitialized(int word)
        {
            if(initialized||initializedWordBits==null)return;
            uint bit=1u<<(word&31);int group=word/32;
            if((initializedWordBits[group]&bit)!=0)return;
            initializedWordBits[group]|=bit;
            if(++initializedWordCount==previousWords.Length)initialized=true;
        }
        void ResetRangeInitialization()
        {
            initializedWordCount=0;
            if(initializedWordBits!=null)Array.Clear(initializedWordBits,0,initializedWordBits.Length);
        }
        void ValidateRange(int firstWord,int wordCount,int groupStride)
        {
            if(groupStride<1)throw new ArgumentOutOfRangeException(nameof(groupStride));
            if(firstWord<0||(firstWord&31)!=0||wordCount<0||firstWord>previousWords.Length)
                throw new ArgumentOutOfRangeException(nameof(firstWord));
            if(wordCount==0)return;
            long last=firstWord+(long)((wordCount-1)/32)*32*groupStride+(wordCount-1)%32;
            if(last>=previousWords.Length)throw new ArgumentOutOfRangeException(nameof(wordCount));
            if((wordCount&31)!=0&&last!=previousWords.Length-1)
                throw new ArgumentException("Only the global tail can contain a partial mask group.",nameof(wordCount));
        }
        internal void AdvanceGpuRepairsRange(int firstWord,int wordCount,int groupStride=1)
        {
            ValidateRange(firstWord,wordCount,groupStride);
            int groups=(wordCount+31)/32;
            for(int local=0;local<groups;local++)
            {
                int group=firstWord/32+local*groupStride;
                previousGpuRepairs[group]=gpuRepairs[group];gpuRepairs[group]=0;
            }
        }
        internal unsafe bool UpdateRange(uint[] packed,int firstWord,int wordCount,int maskOffset=-1,int groupStride=1)
        {
            ValidateRange(firstWord,wordCount,groupStride);
            if(packed==null)throw new ArgumentNullException(nameof(packed));
            if(packed.Length<4||wordCount>packed.Length-4)throw new ArgumentException("Packed range is too short.",nameof(packed));
            int groups=(wordCount+31)/32,firstGroup=firstWord/32;
            if(maskOffset < -1)throw new ArgumentOutOfRangeException(nameof(maskOffset));
            if(maskOffset>=0)
            {
                if(maskOffset<4+wordCount+1||maskOffset>packed.Length||groups>packed.Length-maskOffset)
                    throw new ArgumentException("Invalid local GPU mask range.",nameof(maskOffset));
                int tail=wordCount&31;
                if(tail!=0&&(packed[maskOffset+groups-1]&~((1u<<tail)-1u))!=0)
                    throw new ArgumentException("GPU mask exceeds local range.",nameof(packed));
            }
            if(!initialized&&initializedWordBits==null&&previousWords.Length!=0)
                initializedWordBits=new uint[(previousWords.Length+31)/32];
            LastRepairWords=0;LastForcedWords=LastIgnoredWords=0;
            ChangedCount=RawChangedCount=ExaminedWords=ScannedWords=0;
            bool hasForced=forcedWordCount!=0,hasIgnored=ignoredWordCount!=0;
            int dirty=0;bool unseen=false;
            // A fully initialized, ordinary linear scan needs no metadata
            // discovery pass: it visits every word anyway. As with N1 Update,
            // LastRepairWords is zero when no GPU bitmap is being repaired.
            if(maskOffset>=0||!initialized||hasForced||hasIgnored)
            for(int local=0,group=firstGroup;local<groups;local++,group+=groupStride)
            {
                int remaining=wordCount-local*32;
                uint valid=remaining>=32?uint.MaxValue:(1u<<remaining)-1u;
                uint forced=hasForced?forcedWordBits[group]&valid:0u;
                uint ignored=hasIgnored?ignoredWordBits[group]&valid:0u;
                if(forced!=0)LastForcedWords+=PopCount(forced);
                if(ignored!=0)LastIgnoredWords+=PopCount(ignored);
                uint repair=0;
                if(maskOffset>=0)
                {
                    repair=(gpuRepairs[group]|previousGpuRepairs[group])&valid;
                    if(repair!=0)LastRepairWords+=PopCount(repair);
                }
                uint missing=initialized?0u:valid&~initializedWordBits[group];unseen|=missing!=0;
                if(maskOffset>=0)
                {
                    uint bits=(packed[maskOffset+local]|forced|repair|missing)&valid;
                    dirtyWordBits[group]=bits;if(bits!=0)dirty+=PopCount(bits);
                }
            }
            bool sparse=maskOffset>=0&&!unseen&&dirty<=Math.Max(32,wordCount/8);
            LastScanMode=sparse?2:maskOffset>=0&&!unseen?3:unseen||LastForcedWords!=0||LastIgnoredWords!=0?1:0;
            if(!sparse)
            {
                ScannedWords=wordCount;
                bool observeTiny=tinyHoleFiltering,special=LastForcedWords!=0||LastIgnoredWords!=0;
                fixed(uint* packetBase=packed)
                fixed(uint* previous=previousWords)
                for(int local=0,group=firstGroup;local<groups;local++,group+=groupStride)
                {
                    int first=group*32,length=Math.Min(32,wordCount-local*32),offset=0;
                    uint* packet=packetBase+4+local*32;
                    // Initial/partially initialized ranges retain the exact
                    // per-word initialization and legacy linear slow path.
                    if(!unseen)
                    {
                        int full=first+length==previousWords.Length?length-1:length;
                        uint specialBits=special?forcedWordBits[group]|ignoredWordBits[group]:0u;
                        for(;offset+3<full;offset+=4)
                        {
                            int word=first+offset;
                            uint ra=packet[offset],rb=packet[offset+1],rc=packet[offset+2],rd=packet[offset+3];
                            uint a=ra&StateMask,b=rb&StateMask,c=rc&StateMask,d=rd&StateMask;
                            if(specialBits!=0&&((specialBits>>offset)&15u)!=0)
                            {
                                ScanWord(word,ra,StateMask,observeTiny);ScanWord(word+1,rb,StateMask,observeTiny);
                                ScanWord(word+2,rc,StateMask,observeTiny);ScanWord(word+3,rd,StateMask,observeTiny);
                                continue;
                            }
                            // Match the old full linear path, including its
                            // intentionally unchanged reason33 history policy.
                            if(observeTiny&&((ra|rb|rc|rd)&0x80808080u)!=0)
                            {
                                if(a!=previous[word]||(ra&(ra>>5)&0x04040404u)!=0)ProcessWord(word,a,0,ra);
                                if(b!=previous[word+1]||(rb&(rb>>5)&0x04040404u)!=0)ProcessWord(word+1,b,0,rb);
                                if(c!=previous[word+2]||(rc&(rc>>5)&0x04040404u)!=0)ProcessWord(word+2,c,0,rc);
                                if(d!=previous[word+3]||(rd&(rd>>5)&0x04040404u)!=0)ProcessWord(word+3,d,0,rd);
                            }
                            else
                            {
                                if(a!=previous[word])ProcessWord(word,a,0,ra);
                                if(b!=previous[word+1])ProcessWord(word+1,b,0,rb);
                                if(c!=previous[word+2])ProcessWord(word+2,c,0,rc);
                                if(d!=previous[word+3])ProcessWord(word+3,d,0,rd);
                            }
                        }
                    }
                    for(;offset<length;offset++)
                    {
                        int word=first+offset;
                        ScanWord(word,packet[offset],word==previousWords.Length-1?lastWordMask:StateMask,observeTiny);
                    }
                }
            }
            else for(int local=0,group=firstGroup;local<groups;local++,group+=groupStride)
            {
                uint bits=dirtyWordBits[group];int first=group*32,packetOffset=4+local*32;
                while(bits!=0)
                {
                    uint low=bits&unchecked(0u-bits);int lane=BitIndex[(low*0x077CB531u)>>27];bits&=bits-1;
                    int word=first+lane;ScannedWords++;
                    // Match UpdateGpuMask: a marked reason33 exit must evaluate
                    // tiny history even when its raw state bits did not change.
                    ref var metadata=ref wordMetadata[word];uint raw=packed[packetOffset+lane];
                    uint current=raw&(word==previousWords.Length-1?lastWordMask:StateMask);
                    if(hasIgnored){uint ignored=metadata.Ignored;current&=~(ignored&~(current>>1));}
                    uint forced=hasForced?metadata.Forced:0u;if(forced!=0)ConsumeForce(word);
                    if(current!=previousWords[word]||forced!=0||tinyHoleFiltering)ProcessWord(word,current,forced,raw);
                }
            }
            if(previousWords.Length==0)initialized=true;
            return sparse;
        }
    }
}
