#!/usr/bin/env python3
"""Render the source CUI anchor layout; native item icons use vector placeholders. No live UI."""
import argparse,csv
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--output',type=Path,default=ROOT/'docs/design/assets/m249-upgrade-economy/forge-ui.svg');p.add_argument('--png',type=Path);p.add_argument('--entry-output',type=Path);p.add_argument('--entry-png',type=Path);a=p.parse_args()
 source=(ROOT/'src/plugins/M249Forge.cs').read_text()
 for token in ('OffsetMin = "-330 -190"','OffsetMax = "330 190"','x=.04f+n*.15f','x+.13f,.85f','"0.08 0.30","0.27 0.57"','"0.29 0.37","0.42 0.52"','"0.43 0.37","0.54 0.52"','"0.58 0.37","0.88 0.52"','"0.58 0.32"','"0.88 0.34"','"0.05 0.09","0.31 0.22"','"0.32 0.09","0.59 0.22"','"0.65 0.075","0.94 0.23"'):
  if token not in source:raise SystemExit('Preview layout needs source reconciliation: '+token)
 import matplotlib
 matplotlib.use('Agg')
 import matplotlib.pyplot as plt
 from matplotlib.patches import Rectangle
 from matplotlib.font_manager import FontProperties
 font=Path('/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc')
 if font.exists():plt.rcParams['font.family']=FontProperties(fname=font).get_name()
 plt.rcParams.update({'svg.fonttype':'none','svg.hashsalt':'m249-forge-ui-v1','axes.unicode_minus':False})
 fig=plt.figure(figsize=(8.8,5.07),facecolor='#101310');ax=fig.add_axes([0,0,1,1]);ax.set_xlim(0,660);ax.set_ylim(0,380);ax.axis('off');ax.set_facecolor('#181b19')
 def box(x,y,w,h,c):ax.add_patch(Rectangle((x*660,y*380),w*660,h*380,facecolor=c,edgecolor='none'))
 def text(t,x,y,size=15,c='#ebebe6'):ax.text(x*660,y*380,t,ha='center',va='center',fontsize=size,color=c)
 def gun(x,y,w=.09,h=.06):
  # Neutral silhouette stands in for the client-rendered ItemId/SkinId icon.
  box(x,y,w,h,'#b8bdb4');box(x+w*.75,y+h*.2,w*.65,h*.27,'#b8bdb4');box(x+w*.25,y-h*.52,w*.23,h*.55,'#8e968a');box(x-w*.27,y+h*.15,w*.28,h*.60,'#8e968a')
 box(0,0,1,1,'#181b19');text('武器合成',.19,.93,18);text('×',.955,.93,21)
 rows=list(csv.DictReader((ROOT/'config-templates/m249-forge/recipes.csv').open(encoding='utf-8-sig')))
 selected=min(6,len(rows)-1);recipe=rows[selected];current=int(rows[selected-1]['multiplier']) if selected else 1
 levels=(0,int(rows[min(1,len(rows)-1)]['multiplier']),current,0,0,0)
 for n,level in enumerate(levels):
  x=.04+n*.15;box(x,.64,.13,.21,'#597a45' if n==2 else '#2e302e');gun(x+.031,.73,.065,.045)
  if level:text(str(level)+'倍',x+.065,.665,11)
 gun(.11,.42,.12,.055);text(str(current)+'倍',.355,.445,23);text('→',.485,.445,26);text(recipe['multiplier']+'倍',.73,.445,26);box(.58,.32,.30,.02,'#73ad4a')
 text('M249 × '+recipe['materials'],.18,.155,15);text(recipe['coins']+' 猫币',.455,.155,15);box(.65,.075,.29,.155,'#4a7a40');text('升级',.795,.1525,17)
 a.output.parent.mkdir(parents=True,exist_ok=True);fig.savefig(a.output,metadata={'Date':None});a.output.write_text('\n'.join(line.rstrip() for line in a.output.read_text().splitlines())+'\n')
 if a.png:fig.savefig(a.png,dpi=150)
 plt.close(fig);print(a.output)
 if a.entry_output:
  for token in ('UiLayer(p), Entry','techTree?"-250 -105"','techTree?"-70 -67"'):
   if token not in source:raise SystemExit('Native entry preview needs source reconciliation: '+token)
  fig,ax=plt.subplots(figsize=(12.8,7.2));fig.subplots_adjust(0,0,1,1);fig.patch.set_facecolor('#141714');ax.set_facecolor('#141714');ax.set_xlim(0,1920);ax.set_ylim(0,1080);ax.axis('off')
  ax.add_patch(Rectangle((40,40),1840,1000,fill=False,edgecolor='#454b43',linewidth=1))
  ax.text(960,540,'原生科技树区域（示意）',ha='center',va='center',color='#697165',fontsize=22)
  ax.add_patch(Rectangle((1670,975),180,38,facecolor='#386e38',edgecolor='none'))
  ax.text(1760,994,'武器合成',ha='center',va='center',color='white',fontsize=7.2)
  a.entry_output.parent.mkdir(parents=True,exist_ok=True);fig.savefig(a.entry_output,metadata={'Date':None})
  a.entry_output.write_text('\n'.join(line.rstrip() for line in a.entry_output.read_text().splitlines())+'\n')
  if a.entry_png:fig.savefig(a.entry_png,dpi=150)
  plt.close(fig);print(a.entry_output)
if __name__=='__main__':main()
