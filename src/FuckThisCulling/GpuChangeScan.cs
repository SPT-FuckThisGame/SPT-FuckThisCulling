using System;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityDeltaCache
    {
        internal int LastRepairWords { get; private set; }
        static readonly int[] BitIndex={0,1,28,2,29,14,24,3,30,22,20,15,25,17,4,8,31,27,13,23,21,19,16,7,26,12,18,6,11,5,10,9};
        internal bool UpdateGpuMask(uint[] packed,int maskOffset,int offset=4)
        {
            if(packed==null)throw new ArgumentNullException(nameof(packed));
            int words=previousWords.Length,maskWords=(words+31)/32;
            if(offset<0||offset>packed.Length||words>packed.Length-offset)throw new ArgumentException("Invalid packed range");
            if(maskOffset<offset+words||maskOffset>packed.Length||maskWords>packed.Length-maskOffset)throw new ArgumentException("Invalid GPU mask range");
            int tail=words&31;
            if(tail!=0&&(packed[maskOffset+maskWords-1]&~((1u<<tail)-1))!=0)throw new ArgumentException("GPU mask exceeds packed capacity");
            if(!initialized){Update(packed,offset);return false;}
            int dirty=0;LastRepairWords=0;
            for(int i=0;i<maskWords;i++){
                uint repair=gpuRepairs[i]|previousGpuRepairs[i];if(repair!=0)LastRepairWords+=PopCount(repair);
                uint v=packed[maskOffset+i]|forcedWordBits[i]|repair;dirtyWordBits[i]=v;if(v!=0)dirty+=PopCount(v);
            }
            // Iterating dense bit lists can cost more than the existing linear
            // scan. Keep the complete packet as an inexpensive dense fallback.
            if(dirty>Math.Max(32,words/8)){Update(packed,offset);LastScanMode=3;return false;}
            LastScanMode=2;LastForcedWords=forcedWordCount;LastIgnoredWords=ignoredWordCount;
            ChangedCount=RawChangedCount=ExaminedWords=ScannedWords=0;
            for(int group=0;group<maskWords;group++)
            {
                uint bits=dirtyWordBits[group];
                while(bits!=0)
                {
                    uint low=bits&unchecked(0u-bits);int lane=BitIndex[(low*0x077CB531u)>>27];bits&=bits-1;
                    int word=group*32+lane;ScannedWords++;
                    ref var metadata=ref wordMetadata[word];
                    uint current=packed[offset+word]&(word==words-1?lastWordMask:StateMask);
                    if(ignoredWordCount!=0){uint ignored=metadata.Ignored;current&=~(ignored&~(current>>1));}
                    uint forced=metadata.Forced;if(forced!=0)ConsumeForce(word);
                    // Reason-only transitions out of tiny-hole occlusion can clear
                    // a canonical held-visible decision; the GPU marks those too.
                    if(current!=previousWords[word]||forced!=0||tinyHoleFiltering)
                        ProcessWord(word,current,forced,packed[offset+word]);
                }
            }
            return true;
        }
        static int PopCount(uint v)
        {
            v-=v>>1&0x55555555u;v=(v&0x33333333u)+(v>>2&0x33333333u);
            return (int)(((v+(v>>4)&0x0F0F0F0Fu)*0x01010101u)>>24);
        }
    }
}
