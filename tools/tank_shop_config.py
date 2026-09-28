#!/usr/bin/env python3
"""Add only the approved four tank signals to GUIShop, preserving every other item/category."""
import argparse,copy,json,datetime,shutil
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
ROWS=[('简单',78802410201,60,30),('中等',78802410202,100,50),('困难',78802410203,140,70),('精英',78802410204,180,90)]
def prepare(config):
 result=copy.deepcopy(config);catalog=result['Shop - Shop List'];category=result['Shop - Shop Categories']['挑战补给']
 if not category['EnabledCategory']:raise ValueError('Challenge shop category is disabled')
 for name,skin,buy,sell in ROWS:
  key='坦克烟 - '+name
  if key in catalog and (catalog[key]['Shortname']!='supply.signal' or catalog[key]['SkinId']!=skin):raise ValueError('Existing item identity conflict: '+key)
  item=copy.deepcopy(catalog.get(key,catalog['Supply Signal']))
  item.update(DisplayName=key,Shortname='supply.signal',SkinId=skin,EnableBuy=True,EnableSell=True,BuyPrice=buy,SellPrice=sell,BuyLimit=0,SellLimit=0,BuyCooldown=0,SellCooldown=0,BuyQuantity=[1],SellQuantity=[1],BuyLimitResetCoolDown=0,SellLimitResetCoolDown=0,SwapLimitToQuantityBuyLimit=True,SwapLimitToQuantitySoldLimit=True,Command=[],RunCommandAndCustomShopItem=False,CraftAsDisplayName=False,KitName='',Image='')
  catalog[key]=item
  if key not in category['Items']:category['Items'].append(key)
 return result

def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--apply',action='store_true');args=parser.parse_args()
 path=ROOT/'carbon/configs/GUIShop.json';original=path.read_bytes();config=json.loads(original);result=prepare(config)
 assert prepare(result)==result
 keys={'坦克烟 - '+row[0] for row in ROWS}
 assert {k:v for k,v in result['Shop - Shop List'].items() if k not in keys}=={k:v for k,v in config['Shop - Shop List'].items() if k not in keys}
 for key,value in config['Shop - Shop Categories'].items():
  if key!='挑战补给':assert result['Shop - Shop Categories'][key]==value
 for row in ROWS:print(f'{row[0]}: buy {row[2]}, sell {row[3]}, skin {row[1]}, no added quota')
 if not args.apply:print('Dry run; runtime unchanged');return
 if path.read_bytes()!=original:raise RuntimeError('Shop configuration changed during preparation')
 backup=ROOT/'backups'/('tank-shop-'+datetime.datetime.now().strftime('%Y%m%d-%H%M%S'));backup.mkdir(parents=True);shutil.copy2(path,backup/path.name)
 temp=path.with_suffix('.tank-new');temp.write_text(json.dumps(result,ensure_ascii=False,indent=2)+'\n');temp.replace(path)
 print('Applied exact tank catalog; reload GUIShop after verifying TankChallenge readiness')
if __name__=='__main__':main()
