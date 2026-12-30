import { useEffect, useRef, useState } from 'react';
import { Button, Segmented, Switch } from 'antd';
import { ReloadOutlined } from '@ant-design/icons';
import { api, ApiError } from './api';
import { useGmRead } from './useGmRead';
import { useNotiBar } from './NotiBar';
import { LockBanner, PageHead, Panel } from './ui';

type Option = { key: string; name: string; group: 'event' | 'premium'; condition: string; enabled: boolean };
type Settings = { enabled: boolean; revision: number; items: Option[] };
const groups = { event: '活动', premium: '契约与会员' };
const filters = [{ label: '全部', value: 'all' }, ...Object.entries(groups).map(([value, label]) => ({ value, label }))];

export function BannerSettingsView({ onExpired, onDenied }: { onExpired: () => void; onDenied: () => void }) {
  const current = useGmRead<Settings>('banner-settings', onExpired, onDenied);
  const [saved, setSaved] = useState<Settings>();
  const [filter, setFilter] = useState('all');
  const [pending, setPending] = useState<string>();
  const [locked, setLocked] = useState(false);
  const noti = useNotiBar();
  const alive = useRef(true);
  const writing = useRef(false);
  useEffect(() => { alive.current = true; return () => { alive.current = false; }; }, []);
  const settings = saved ?? current.data;

  function refresh() {
    if (writing.current || current.busy) return;
    setSaved(undefined);
    setLocked(false);
    current.refresh();
  }

  async function change(key: string, enabled: boolean, name: string) {
    if (writing.current || !settings || locked || current.busy) return;
    writing.current = true;
    setPending(key);
    try {
      const next = await api<Settings>('banner-settings', { revision: settings.revision, key, enabled });
      if (!alive.current) return;
      setSaved(next);
      const target = key === 'master' ? name : `${name}横幅`;
      noti.success(target + (enabled ? '已开启' : '已关闭'));
    } catch (failure) {
      if (!alive.current) return;
      if (failure instanceof ApiError && failure.status === 401) onExpired();
      else if (failure instanceof ApiError && failure.status === 403) onDenied();
      else {
        if (!(failure instanceof ApiError) || failure.status >= 500 || failure.status === 409 || failure.outcome === 'unknown') setLocked(true);
        noti.failure(failure);
      }
    } finally {
      writing.current = false;
      if (alive.current) setPending(undefined);
    }
  }

  function toggle(key: string, name: string, enabled: boolean) {
    return <Switch aria-label={name} checked={enabled} loading={pending === key}
      disabled={locked || !!pending || current.busy || (key !== 'master' && !settings?.enabled)}
      onChange={value => void change(key, value, name)} />;
  }

  return <div className="page">
    <PageHead title="横幅设置">
      <Button size="small" icon={<ReloadOutlined />} loading={current.busy} disabled={!!pending} onClick={refresh}>重新读取</Button>
    </PageHead>
    {locked && <LockBanner onReload={refresh} busy={current.busy} what="横幅设置" />}
    {!settings ? <div className="empty-line">{current.busy ? '正在读取…' : '读取失败，请重新读取'}</div> : <>
      <Panel title="全服横幅" tools={toggle('master', '横幅总开关', settings.enabled)}>
        {settings.enabled ? '开关即时保存，只控制下列横幅。活动开放、契约权益和商品购买不受影响。' :
          '已暂停所有下列横幅，单项选择已保留。重新开启后按原选择显示。'}
        <div className="banner-note">需要配套客户端。开启后等下次触发，不会立即补播。</div>
      </Panel>
      <div><Segmented aria-label="横幅分类" options={filters} value={filter} onChange={setFilter} /></div>
      <div className="banner-groups">
        {(['event', 'premium'] as const).filter(group => filter === 'all' || group === filter).map(group => {
          const rows = settings.items.filter(item => item.group === group);
          return <Panel key={group} title={groups[group]} count={rows.filter(item => item.enabled).length + ' / ' + rows.length}
            tools={settings.enabled ? '允许显示' : '已保留的选择'} flush>
            {rows.map(item => <div className={'sw-row' + (settings.enabled ? '' : ' muted')} key={item.key}>
              <div className="name">{item.name}<div className="banner-note">{item.condition}</div></div>
              {toggle(item.key, item.name, item.enabled)}
            </div>)}
          </Panel>;
        })}
      </div>
    </>}
  </div>;
}
