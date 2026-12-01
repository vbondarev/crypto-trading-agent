"""Coin-independent one-position linear USDT replay. Explicit sizing and costs."""
import bisect
import math
from .indicators import iso, MINUTE


def validate_config(cfg):
    for key in ('deposit_usdt','leverage','maker_fee','taker_fee','offsets','weights','mode','side','exit','pnl','stop','slippage','reinvest','allow_entry_on_exit_bar'):
        if key not in cfg: raise ValueError('Missing engine parameter: '+key)
    for key in ('deposit_usdt','leverage','maker_fee','taker_fee','pnl','slippage','reinvest'):
        if not math.isfinite(cfg[key]): raise ValueError('Non-finite engine parameter: '+key)
    if cfg['side'] not in (-1,1) or cfg['mode'] not in ('SIMPLE','CUSTOM','SIGNAL'):
        raise ValueError('Invalid direction or mode')
    if not cfg['deposit_usdt']>0 or not cfg['leverage']>0:
        raise ValueError('Sizing must be positive')
    if len(cfg['offsets'])!=len(cfg['weights']) or not cfg['weights'] or min(cfg['weights'])<=0:
        raise ValueError('Invalid grid weights')
    if cfg['offsets'][0]!=0 or any(b<a for a,b in zip(cfg['offsets'],cfg['offsets'][1:])):
        raise ValueError('Grid offsets must start at zero and be monotone')
    if min(cfg['maker_fee'],cfg['taker_fee'],cfg['pnl'])<0:
        raise ValueError('Negative cost or profit threshold')
    if cfg['stop'] is not None and cfg['stop']<=0:
        raise ValueError('Stop must be positive or null')
    if not isinstance(cfg['allow_entry_on_exit_bar'],bool):
        raise ValueError('Entry/exit event ordering must be explicit')
    resting_limit = cfg.get('max_resting_limits')
    if resting_limit is not None and (type(resting_limit) is not int or resting_limit < 1):
        raise ValueError('Maximum resting limits must be a positive integer')

def step(v,size,up=False):
    return (math.ceil(v/size-1e-9) if up else math.floor(v/size+1e-9))*size

def _position_snapshot(position):
    if position is None:
        return None
    filled = position['filled']
    return dict(entry_utc=iso(position['entry_ms']), filled=filled,
                grid_size=len(position['orders']), quantity=position['q'],
                average_entry=position['cost']/position['q'],
                next_order_price=(position['orders'][filled][0]
                                  if filled < len(position['orders']) else None))


def simulate(data,events,exits,cfg,start,end, *, on_minute=None, add_events=None,
             diagnose_at=None):
    validate_config(cfg)
    maker,taker=cfg['maker_fee'],cfg['taker_fee']
    rows,marks,funding,instrument=data
    timestamps=[r[0] for r in rows]
    first=bisect.bisect_left(timestamps,start);last=bisect.bisect_left(timestamps,end)
    tick=float(instrument['priceFilter']['tickSize']);qty_step=float(instrument['lotSizeFilter']['qtyStep'])
    min_qty=float(instrument['lotSizeFilter']['minOrderQty']);min_notional=float(instrument['lotSizeFilter'].get('minNotionalValue',0))
    side=cfg['side'];slip=cfg['slippage'];reinvest=cfg['reinvest']
    offsets=cfg['offsets'];weights=cfg['weights']
    mode=cfg['mode'];exit_kind=cfg['exit'];gate=cfg['pnl']
    stop=cfg['stop'];budget=cfg['deposit_usdt'];position=None;realized=0.;peak=0.;dd=0.;mpu=0.;net_mpu=0.;max_notional=0.
    trades=[];curve=[];entries=0;missed=0;rejects=[];fund=0.;fees=0.;occupied=0;loss_streak=0;max_streak=0;blocked_reentries=0
    if add_events is None:
        add_events=exits.get(cfg.get('add'),set())
    resting_limit=cfg.get('max_resting_limits')
    diagnostic = None
    for idx in range(first,last):
        bar=rows[idx];mark=marks[idx];t,o,h,l,c=bar;close_t=t+MINUTE;closed_this_bar=False
        if close_t == diagnose_at:
            diagnostic = dict(at_utc=iso(close_t), open=o, high=h, low=l, close=c,
                              mark_close=mark[4], position_before=_position_snapshot(position),
                              position_after=None, entry_signal=close_t in events,
                              add_signal=mode=='SIGNAL' and close_t in add_events,
                              entry_outcome='no_signal', exit_check=None)
        if position and t in funding and position['entry_ms']<t:
            payment=-side*position['q']*mark[1]*funding[t]
            position['funding']+=payment;fund+=payment
        if position:
            occupied+=1;fills=0
            while position['filled']<len(offsets):
                # A platform replacement cannot fill before it is submitted.
                # With 1m data, the optional cap assumes replacements are
                # available starting on the following minute.
                if resting_limit is not None and fills>=resting_limit:
                    break
                p,q=position['orders'][position['filled']]
                hit=l<=p if side==1 else h>=p
                if mode=='SIGNAL':hit=close_t in add_events and (c<=p if side==1 else c>=p)
                if not hit or (cfg.get('one_fill') and fills) or (mode=='SIGNAL' and fills):break
                if mode=='SIGNAL':
                    p=c*(1+side*slip)
                    share=position['allocation'][position['filled']]
                    q=step(share/p,qty_step)
                    if q < min_qty or p * q < min_notional:
                        if close_t == diagnose_at:
                            diagnostic['rejected_add'] = dict(
                                order=position['filled'], price=p, quantity=q,
                                notional=p*q,
                            )
                        break
                position['q']+=q;position['cost']+=p*q;position['filled']+=1;fills+=1;position['last_fill']=p
                fee=p*q*(taker if mode=='SIGNAL' else maker)
                position['fees']+=fee;fees+=fee
            q=position['q'];cost=position['cost'];avg=cost/q
            active_stop=position['filled']==len(offsets)
            stop_level=None;stop_hit=False
            if stop is not None and active_stop:
                # Signal add may fill beyond its minimum offset. This last-actual-fill
                # additive stop interpretation is a MODEL ASSUMPTION for SIGNAL only.
                if cfg.get('stop_basis')=='last_fill_percent':
                    stop_level=position['last_fill']*(1-side*stop)
                else:
                    stop_level=(position['last_fill']-side*position['anchor']*stop) if mode=='SIGNAL' else position['anchor']*(1-side*(offsets[-1]+stop))
                stop_level=step(stop_level,tick,side==-1)
                stop_hit=(c<=stop_level if side==1 else c>=stop_level) if cfg.get('stop_close') else (l<=stop_level if side==1 else h>=stop_level)
            market_price=c
            if cfg.get('next_open') and idx+1<len(rows):market_price=rows[idx+1][1]
            target=None;fill=None;reason=None;exit_fee_rate=taker
            if stop_hit:
                fill=(c if cfg.get('stop_close') else (min(o,stop_level) if side==1 else max(o,stop_level)))*(1-side*slip)
                reason='STOP'
            elif exit_kind=='fixed':
                # Round away from entry so the requested gross price profit is met.
                target=step(avg*(1+side*gate),tick,side==1)
                # If a new limit filled in this minute, do not assume TP happened
                # afterwards: wait for the next bar. Stop always has priority.
                if not fills and (h>=target if side==1 else l<=target):
                    fill=target;reason='TP';exit_fee_rate=maker
            elif close_t in exits[exit_kind] and side*(c/avg-1)>=gate:
                fill=market_price*(1-side*slip);reason='SIGNAL'
            if close_t == diagnose_at:
                diagnostic['exit_check'] = dict(
                    position_after_adds=_position_snapshot(position), adds_in_minute=fills,
                    mode=exit_kind, signal=exit_kind!='fixed' and close_t in exits[exit_kind],
                    pnl_fraction=side*(c/avg-1), min_pnl_fraction=gate,
                    stop_price=stop_level, stop_hit=stop_hit, fixed_tp_price=target,
                    exit_reason=reason, exit_price=fill,
                )
            adverse=l if side==1 else h
            mark_adverse=mark[3] if side==1 else mark[2]
            if stop_hit:
                adverse=(min(l,fill) if side==1 else max(h,fill)) if cfg.get('stop_close') else fill
                mark_adverse=adverse
            floating=side*(q*adverse-cost)
            mark_floating=side*(q*mark_adverse-cost)-position['fees']+position['funding']-q*mark_adverse*taker
            position['mpu']=min(position['mpu'],floating);mpu=min(mpu,floating);net_mpu=min(net_mpu,mark_floating)
            max_notional=max(max_notional,cost);dd=max(dd,peak-(realized+mark_floating))
            if fill is not None:
                fee=q*fill*exit_fee_rate;fees+=fee
                price_pnl=side*(q*fill-cost);total_fees=position['fees']+fee
                net_ex=price_pnl-total_fees;net=net_ex+position['funding'];realized+=net
                budget+=max(0,net_ex)*reinvest
                loss_streak=loss_streak+1 if net<0 else 0;max_streak=max(max_streak,loss_streak)
                trades.append(dict(entry_utc=iso(position['entry_ms']),exit_utc=iso(close_t),duration_hours=(close_t-position['entry_ms'])/3600000,
                                   filled=position['filled'],average_entry=avg,exit_price=fill,quantity=q,notional=cost,
                                   price_pnl=price_pnl,fees=total_fees,funding=position['funding'],net=net,mpu=position['mpu'],exit_reason=reason))
                position=None;closed_this_bar=True
        if close_t in events:
            entries+=1
            if position:missed+=1
            elif closed_this_bar and not cfg['allow_entry_on_exit_bar']:
                missed+=1;blocked_reentries+=1
            else:
                raw_entry=c
                if cfg.get('next_open') and idx+1<len(rows):raw_entry=rows[idx+1][1]
                price=raw_entry*(1+side*slip)
                allocations=[budget*cfg['leverage']*w/sum(weights) for w in weights]
                orders=[]
                for j,offset in enumerate(offsets):
                    round_up=(side==-1) if cfg.get('limit_rounding')!='floor' else False
                    p=price if j==0 else step(price*(1-side*offset),tick,round_up)
                    q=step(allocations[j]/p,qty_step)
                    if q<min_qty or p*q<min_notional:rejects.append(dict(t=iso(close_t),order=j,quantity=q))
                    orders.append((p,q))
                if rejects and rejects[-1]['t']==iso(close_t):
                    if close_t == diagnose_at:
                        diagnostic['entry_outcome'] = 'grid_rejected'
                        diagnostic['rejected_orders'] = [
                            order for order in rejects if order['t'] == iso(close_t)
                        ]
                    continue
                p,q=orders[0];fee=p*q*taker;fees+=fee
                position=dict(entry_ms=close_t,anchor=price,last_fill=price,q=q,cost=p*q,orders=orders,allocation=allocations,filled=1,fees=fee,funding=0.,mpu=0.)
        if close_t == diagnose_at:
            diagnostic['position_after'] = _position_snapshot(position)
            if diagnostic['entry_signal']:
                if position and position['entry_ms'] == close_t:
                    diagnostic['entry_outcome'] = 'opened'
                else:
                    diagnostic['entry_outcome'] = 'position_open' if position else 'same_bar_reentry_blocked'
        net_open=0.
        if position:net_open=side*(position['q']*mark[4]-position['cost'])-position['fees']+position['funding']-position['q']*mark[4]*taker
        equity=realized+net_open;peak=max(peak,equity);dd=max(dd,peak-equity)
        if on_minute is not None:
            quantity=side*position['q'] if position else 0.
            on_minute(close_t,equity,realized,quantity,mark[4])
        if close_t%86400000==0 or idx==last-1:curve.append(dict(utc=iso(close_t),realized=realized,open_net=net_open,total_net=equity,budget=budget))
    result=dict(start=iso(start),end=iso(end),days=(end-start)/86400000,config=cfg,closed=len(trades),open_count=int(position is not None),
                realized_net=realized,open_net=net_open,total_net=realized+net_open,mpu=-mpu,net_floating_mpu=-net_mpu,equity_dd=dd,
                stop_exits=sum(t['exit_reason']=='STOP' for t in trades),wins=sum(t['net']>0 for t in trades),fees=fees,funding=fund,
                max_notional=max_notional,budget_final=budget,raw_entry_signals=entries,missed=missed,rejected=rejects,
                occupied_pct=occupied/((end-start)/MINUTE)*100,max_losing_streak=max_streak,
                max_hours=max((t['duration_hours'] for t in trades),default=0),
                same_bar_reentries_blocked=blocked_reentries,
                open_position=None if not position else dict(entry_utc=iso(position['entry_ms']),filled=position['filled'],
                                                            average_entry=position['cost']/position['q'],quantity=position['q'],
                                                            net=net_open,days=(end-position['entry_ms'])/86400000,mpu=-position['mpu']))
    if diagnose_at is not None:
        result['diagnostic'] = diagnostic
    assert abs(sum(t['net'] for t in trades)-realized)<1e-7
    assert len(trades)+result['open_count']+missed==entries-len({r['t'] for r in rejects})
    return result,trades,curve
