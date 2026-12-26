using System;
using System.Collections.Generic;
using TheBazaar.UI;

namespace BazaarLensCN {
internal static class ShopRows {
    internal const int Sockets=10;
    internal static int Units(AtlasCardPoolRow row)=>Math.Max(1,Math.Min(3,(int)row.Size));

    // Maximize the number of full rows globally. Trying 3+3+3+1 first would
    // waste a row for four large, four medium and one small item.
    internal static List<int[]> Shapes(int small,int medium,int large){
        var rows=new List<int[]>();
        int total=small+2*medium+3*large;
        for(int n=total/Sockets;n>0;n--){
            for(int l=Math.Min(large,3*n);l>=0;l--){
                int space=Sockets*n-3*l;
                if(space>small+2*medium)break;
                // Pair large cards whenever possible. Each row with an odd
                // number of large cards needs at least one small card.
                int odd=Math.Max(l-2*n,l%2);
                int m=Math.Min(medium,(space-odd)/2);
                int s=space-2*m;
                if(s>small)continue;
                small-=s;medium-=m;large-=l;
                for(int left=n;left>0;left--){
                    int big=l>2*left?3:Math.Min(2,l);
                    int mid=Math.Min(m,(Sockets-3*big)/2);
                    rows.Add(new[]{0,Sockets-3*big-2*mid,mid,big});
                    l-=big;m-=mid;
                }
                rows.Reverse(); // Keep the smaller sizes together at the front.
                break;
            }
            if(rows.Count!=0)break;
        }
        // No full row remains. For large-only merchants this means 3+3+3.
        while(large+medium+small>0){
            int big=Math.Min(large,3);
            int mid=Math.Min(medium,(Sockets-3*big)/2);
            int one=Math.Min(small,Sockets-3*big-2*mid);
            rows.Add(new[]{0,one,mid,big});
            large-=big;medium-=mid;small-=one;
        }
        return rows;
    }
    internal static List<List<AtlasCardPoolRow>> Pack(List<AtlasCardPoolRow> items){
        var queues=new Queue<AtlasCardPoolRow>[4];
        for(int i=1;i<=3;i++)queues[i]=new Queue<AtlasCardPoolRow>();
        foreach(var item in items)queues[Units(item)].Enqueue(item);
        var result=new List<List<AtlasCardPoolRow>>();
        foreach(var shape in Shapes(queues[1].Count,queues[2].Count,queues[3].Count)){
            var row=new List<AtlasCardPoolRow>();
            for(int size=1;size<=3;size++)
                for(int i=0;i<shape[size];i++)row.Add(queues[size].Dequeue());
            result.Add(row);
        }
        return result;
    }
}
}
