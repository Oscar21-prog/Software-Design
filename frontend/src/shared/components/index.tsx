import React, { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { setAppLanguage } from '../../i18n';

export function Button({ variant = 'primary', disabledHint, disabled, children, ...rest }: React.ButtonHTMLAttributes<HTMLButtonElement> & { variant?: 'primary' | 'secondary' | 'destructive'; disabledHint?: string }) {
  return <button {...rest} disabled={disabled} title={disabled && disabledHint ? disabledHint : rest.title} className={`eb-btn eb-btn-${variant} ${rest.className ?? ''}`.trim()}>{children}</button>;
}

export function ErrorBanner({ message }: { message: string | null }) {
  return message ? <div role="alert" className="eb-banner-error">{message}</div> : null;
}

export function FieldError({ message }: { message?: string | null }) {
  return message ? <span className="eb-field-error">{message}</span> : null;
}

export function StatusLabel({ status, tone = 'neutral' }: { status: string; tone?: 'neutral' | 'ok' | 'warn' | 'danger' }) {
  return <span className={tone === 'neutral' ? 'eb-status' : `eb-status eb-status--${tone}`}>{status}</span>;
}

export function EmptyState({ sentence }: { sentence?: string }) {
  const { t } = useTranslation();
  return <div className="eb-card" style={{ textAlign: 'center', color: 'var(--muted)' }}>{sentence || t('common.emptyDefault')}</div>;
}

export function LoadingRows({ count = 3 }: { count?: number }) {
  return <div aria-busy="true">{Array.from({ length: count }).map((_, i) => <div key={i} className="eb-skeleton-row" />)}</div>;
}

export function PageHeader({ title, backTo }: { title: string; backTo?: string }) {
  const nav = useNavigate();
  const { t } = useTranslation();
  return (
    <div style={{ display: 'flex', alignItems: 'center', gap: '.75rem', marginBottom: '1rem' }}>
      {backTo && <button type="button" onClick={() => nav(backTo)} aria-label={t('common.back')} className="eb-btn eb-btn-secondary" style={{ minWidth: 44 }}>&lt;</button>}
      <h1 style={{ fontSize: '1.25rem', margin: 0 }}>{title}</h1>
    </div>
  );
}

export function LanguageSwitch() {
  const { i18n } = useTranslation();
  const cur = i18n.language === 'LT' ? 'LT' : 'EN';
  return (
    <div style={{ display: 'inline-flex', gap: '.25rem' }}>
      {(['EN', 'LT'] as const).map((l) => (
        <button key={l} type="button" onClick={() => setAppLanguage(l)} className={cur === l ? 'eb-btn eb-btn-primary' : 'eb-btn eb-btn-secondary'} style={{ minHeight: 36, padding: '0 .6rem', fontSize: '.8rem' }}>{l}</button>
      ))}
    </div>
  );
}

export function ConfirmationDialog({ open, sentence, requireComment = false, destructive = false, onCancel, onConfirm }: { open: boolean; sentence: string; requireComment?: boolean; destructive?: boolean; onCancel: () => void; onConfirm: (c: string) => void | Promise<void> }) {
  const { t } = useTranslation();
  const [comment, setComment] = useState('');
  const [busy, setBusy] = useState(false);
  if (!open) return null;
  const ok = !requireComment || comment.trim().length > 0;
  return (
    <div className="eb-modal-backdrop" role="dialog" aria-modal="true">
      <div className="eb-modal">
        <p style={{ marginTop: 0, fontWeight: 600 }}>{sentence}</p>
        {requireComment && <div className="eb-field"><label className="eb-label">{t('common.comment')}</label><textarea className="eb-textarea" rows={3} value={comment} onChange={(e) => setComment(e.target.value)} /></div>}
        <div style={{ display: 'flex', gap: '.6rem', justifyContent: 'flex-end' }}>
          <Button variant="secondary" type="button" onClick={onCancel} disabled={busy}>{t('common.cancel')}</Button>
          <Button variant={destructive ? 'destructive' : 'primary'} type="button" disabled={!ok || busy} disabledHint={t('common.commentRequired')} onClick={async () => { setBusy(true); try { await onConfirm(comment.trim()); setComment(''); } finally { setBusy(false); } }}>{t('common.confirm')}</Button>
        </div>
      </div>
    </div>
  );
}

export function OtpDialog({ open, onCancel, onVerify, onResend }: { open: boolean; onCancel: () => void; onVerify: (code: string) => Promise<void>; onResend?: () => Promise<void> }) {
  const { t } = useTranslation();
  const [digits, setDigits] = useState(['', '', '', '', '', '']);
  const [sec, setSec] = useState(300);
  const [cooldown, setCooldown] = useState(30);
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const refs = useRef<Array<HTMLInputElement | null>>([]);
  useEffect(() => {
    if (!open) return;
    setDigits(['', '', '', '', '', '']); setSec(300); setCooldown(30); setErr(null);
    const id = window.setInterval(() => { setSec((s) => (s > 0 ? s - 1 : 0)); setCooldown((c) => (c > 0 ? c - 1 : 0)); }, 1000);
    return () => window.clearInterval(id);
  }, [open]);
  if (!open) return null;
  return (
    <div className="eb-modal-backdrop" role="dialog" aria-modal="true">
      <div className="eb-modal">
        <h3 style={{ marginTop: 0 }}>{t('auth.otpTitle')}</h3>
        <p style={{ color: 'var(--muted)', fontSize: '.9rem' }}>{t('auth.otpHint')}</p>
        <div style={{ display: 'grid', gridTemplateColumns: 'repeat(6,1fr)', gap: '.45rem', margin: '1rem 0' }}>
          {digits.map((d, i) => (
            <input key={i} ref={(el) => { refs.current[i] = el; }} inputMode="numeric" maxLength={1} value={d} className="eb-input" style={{ textAlign: 'center', fontSize: '1.2rem', fontWeight: 700, padding: 0 }}
              onChange={(e) => { const v = e.target.value.replace(/\D/g, '').slice(-1); const n = [...digits]; n[i] = v; setDigits(n); if (v && i < 5) refs.current[i + 1]?.focus(); }} />
          ))}
        </div>
        <p style={{ fontSize: '.82rem', color: 'var(--muted)' }}>{t('auth.otpExpires')}: <strong>{Math.floor(sec / 60)}:{String(sec % 60).padStart(2, '0')}</strong></p>
        <ErrorBanner message={err} />
        <div style={{ display: 'flex', gap: '.5rem', justifyContent: 'space-between', flexWrap: 'wrap' }}>
          <Button variant="secondary" type="button" onClick={onCancel}>{t('common.cancel')}</Button>
          {onResend && <Button variant="secondary" type="button" disabled={cooldown > 0} onClick={async () => { await onResend(); setCooldown(30); setSec(300); }}>{t('auth.otpResend')}{cooldown > 0 ? ` (${cooldown}s)` : ''}</Button>}
          <Button variant="primary" type="button" disabled={digits.join('').length !== 6 || busy || sec === 0} onClick={async () => {
            setBusy(true); setErr(null);
            try { await onVerify(digits.join('')); } catch { setErr(t('auth.otpWrong')); setDigits(['', '', '', '', '', '']); refs.current[0]?.focus(); } finally { setBusy(false); }
          }}>{t('common.confirm')}</Button>
        </div>
      </div>
    </div>
  );
}
