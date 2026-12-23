#!/usr/bin/env python3
"""Incrementally apply approved shop prices/cleanup settings; preserve other purchases.
Runtime accounts/configs remain ignored. --apply backs up and atomically replaces configs.
"""
import argparse,copy,json,datetime,os,tempfile,shutil
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
CATALOG=ROOT/'config-templates/gui-shop/economy-v2-catalog.json'
GROUPS={'基础资源':'基础补缺','武器':'枪械回收','弹药与爆炸物':'战利品收购','组件':'组件回收','枪配':'枪配回收','装备与设施':'装备设施回收','农业沿用试价':'农业收购','农牧产物':'农业收购','农业加工':'农业收购','原版茶':'原版茶回收','普通卡':'卡及蓝图','油井活动卡':'油井卡回收','经营补给':'经营补给','药品':'药品'}
RENAMED_CATEGORIES={'门卡买卖':'卡及蓝图'}
def prepare(current,catalog):
 result=copy.deepcopy(current);items=result['Shop - Shop List']
 raw_categories=result['Shop - Shop Categories']
 categories={}
 for key,val in raw_categories.items():
  target_key=RENAMED_CATEGORIES.get(key,key)
  if target_key not in categories:
   categories[target_key]=val
 result['Shop - Shop Categories']=categories
 safe=[];groups={}
 template=copy.deepcopy(items['Wood']);cat_template=copy.deepcopy(categories['农业收购'])
 for row in catalog['items']+catalog.get('purchases',[]):
  can_sell='sell' in row
  matches=[key for key,data in items.items() if data.get('Shortname')==row['shortname'] and data.get('SkinId',0)==row.get('skin',0) and not data.get('Command') and not data.get('MakeBlueprint')]
  if row.get('shop_key'):
   if row['shop_key'] in items and row['shop_key'] not in matches:raise ValueError('Explicit shop key identity mismatch: '+row['shop_key'])
   matches=[key for key in matches if key==row['shop_key']]
  if len(matches)>1:raise ValueError('Ambiguous catalog identity: '+row['shortname'])
  key=matches[0] if matches else row.get('shop_key',row['name'])
  if key in items and (items[key]['Shortname']!=row['shortname'] or items[key].get('SkinId',0)!=row.get('skin',0)):raise ValueError('Catalog key collision: '+key)
  product=items.setdefault(key,copy.deepcopy(template))
  if not matches:
   product.update({'EnableBuy':False,'BuyLimit':0,'BuyLimitResetCoolDown':0,'BuyPrice':0,'Image':''})
  product.update({'DisplayName':row['name'] if row.get('shop_key') else key,'Shortname':row['shortname'],'ItemId':row['itemid'],'SkinId':row.get('skin',0),'CraftAsDisplayName':bool(row.get('named',False)),'AllowCosmeticSkins':bool(row.get('any_skin',False)),'RequireExactIdentity':bool(row.get('exact_identity',False)),'AllowNativeFoodMetadata':bool(row.get('allow_native_food_metadata',False)),'AllowNativeFrequencyMetadata':bool(row.get('allow_native_frequency_metadata',False)) ,
   'ItemProvider':row.get('provider',''),'UseProviderConditionFactor':bool(row.get('provider_condition_factor',False)),'MakeBlueprint':False,'KitName':'','Command':[],'RunCommandAndCustomShopItem':False,'EnableSell':can_sell,'SellPrice':row.get('sell',0),
   'SellLimit':0,'SellLimitResetCoolDown':0,'SellCooldown':0,'AllowSellOfUsedItems':True,
   'SellQuantity':row.get('sell_quantities',[100,1000,10000] if row['group']=='基础资源' else [1,10,100] if row['shortname'].startswith('ammo.') else [1,3,10])})
  if 'buy'in row:product.update({'EnableBuy':True,'BuyPrice':row['buy'],'BuyLimit':0,'BuyLimitResetCoolDown':0,'BuyQuantity':row.get('buy_quantities',[1,3,10])})
  if row.get('disable_buy'):product['EnableBuy']=False
  if can_sell:safe.append(key)
  groups.setdefault(GROUPS[row['group']],[]).append(key)
 managed={key for keys in groups.values() for key in keys}
 for name,keys in groups.items():
  existing=categories.get(name)
  extras=[k for k in existing['Items']if k not in managed]if existing else []
  cat=categories.setdefault(name,copy.deepcopy(cat_template))
  cat.update({'DisplayName':name,'EnabledCategory':True,'Permission':'','Currency':'','EnableNPC':False,'NPCId':'','NpcIds':[],
   'Items':keys+extras,'Description':('[富裕部] 余额：{0} 猫币。农牧产物与烘焙可批量上缴，默认清包保留。' if name=='农业收购' else '[富裕部] 余额：{0} 猫币。仅收无皮肤原版茶，插件药品请往友爱部药品窗口；默认清包保留。' if name=='原版茶回收' else '[友爱部] 余额：{0} 猫币。吃枣药丸可购可卖；亚硝酸钠与碎玻璃仅售。默认清包保留，华子按余口折价。' if name=='药品' else '[富裕部] 余额：{0} 猫币。园区核准家园设施、照明与装饰配给。' if name=='经营补给' else '[和平部] 余额：{0} 猫币。门卡与三档科技树蓝图买卖窗口，默认清包保留。' if name=='卡及蓝图' else '[和平部] 余额：{0} 猫币。回收不限额，装备按耐久折价；点“一键清包”仅清主背包。')})
 # Retired native definitions remain documented, but cannot reappear through legacy category extras.
 retired={row['shortname'] for row in catalog.get('retired_items',[])}
 retired_keys={key for key,value in items.items() if value.get('Shortname') in retired}
 for key in retired_keys:items[key]['EnableBuy']=False;items[key]['EnableSell']=False
 for category in categories.values():category['Items']=[key for key in category['Items'] if key not in retired_keys]
 result['Safe recycling item keys']=safe
 result['Enable Shop Sell All Button']=True
 # Legacy or deferred rows must not silently restore quotas.
 for product in items.values():product['SellLimit']=0;product['SellLimitResetCoolDown']=0
 result['Set Default Global Shop to open']='战利品收购'
 cleanup={'Enabled':True,'Permission':'guishop.use','ChatCommand':'clearbag','ScalePriceByCondition':True,'AllowNamedOrSkinnedCleanup':False,'PreviewSeconds':60,
  'DefaultSellShortnames':[r['shortname']for r in catalog['items']if r['cleanup']]}
 cleanup['InventoryButton']={'Enabled': True, 'RefreshSeconds': 1.0, 'AnchorMin': '1 1', 'AnchorMax': '1 1', 'OffsetMin': '-190 -100', 'OffsetMax': '-30 -65', 'Color': '0.18 0.45 0.26 0.95', 'FontSize': 16}
 return result,cleanup

def atomic_write(path,data):
 fd,tmp=tempfile.mkstemp(prefix='.'+path.stem+'-',suffix='.json',dir=path.parent)
 try:
  with os.fdopen(fd,'w')as f:json.dump(data,f,ensure_ascii=False,indent=2);f.write('\n');f.flush();os.fsync(f.fileno())
  os.replace(tmp,path)
 finally:
  if os.path.exists(tmp):os.unlink(tmp)
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--apply',action='store_true');args=parser.parse_args()
 target=ROOT/'carbon/configs/GUIShop.json';raw=target.read_bytes();current=json.loads(raw);catalog=json.loads(CATALOG.read_text())
 result,cleanup=prepare(current,catalog);print(f"Recycling catalog: {len(result['Safe recycling item keys'])}; purchase-only: {len(catalog.get('purchases',[]))}; cleanup: {len(cleanup['DefaultSellShortnames'])}; active categories: {sum(c['EnabledCategory']for c in result['Shop - Shop Categories'].values())}")
 if not args.apply:print('Dry run only');return
 if target.read_bytes()!=raw:raise RuntimeError('Live config changed; rerun review')
 backup=ROOT/'backups'/('economy-v2-'+datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%SZ'));backup.mkdir(parents=True,exist_ok=False)
 shutil.copy2(target,backup/'GUIShop.json')
 other=ROOT/'carbon/configs/ShopRecycling.json'
 if other.exists():shutil.copy2(other,backup/'ShopRecycling.json')
 atomic_write(target,result);atomic_write(other,cleanup)
 print('Applied; backup: '+str(backup.relative_to(ROOT)))
if __name__=='__main__':main()
