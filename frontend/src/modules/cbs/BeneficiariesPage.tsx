import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button, ConfirmationDialog, EmptyState, ErrorBanner, FieldError, PageHeader } from '../../shared/components';
import { Beneficiary, cbsApi, isValidIban } from './api';
import './i18n';

const errorText = (e: unknown) => (e instanceof Error ? e.message : 'Request failed.');

/** W-CBS-07 Saved recipients (PAY-05), opened from More. */
export function BeneficiariesPage() {
  return <RecipientList />;
}

/** In selection mode (from W-CBS-05) a tap returns the recipient; otherwise Edit and Delete. */
export function RecipientList({ selectMode = false, onSelect, onBack }: {
  selectMode?: boolean; onSelect?: (b: Beneficiary) => void; onBack?: () => void;
}) {
  const { t } = useTranslation();
  const [items, setItems] = useState<Beneficiary[]>([]);
  const [search, setSearch] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<Partial<Beneficiary> | null>(null);
  const [deleting, setDeleting] = useState<Beneficiary | null>(null);

  const load = useCallback(() => {
    cbsApi.beneficiaries(search || undefined).then(setItems).catch((e) => setError(errorText(e)));
  }, [search]);
  useEffect(() => { const id = window.setTimeout(load, 250); return () => window.clearTimeout(id); }, [load]);

  return (
    <div>
      {onBack
        ? <div style={{ display: 'flex', gap: '.75rem', alignItems: 'center', marginBottom: '1rem' }}>
            <Button variant="secondary" type="button" onClick={onBack} style={{ minWidth: 44 }}>&lt;</Button>
            <h1 style={{ fontSize: '1.25rem', margin: 0 }}>{t('cbsMod.recipients')}</h1>
          </div>
        : <PageHeader title={t('cbsMod.recipients')} backTo="/app/more" />}
      <ErrorBanner message={error} />
      <div style={{ display: 'flex', gap: '.5rem', marginBottom: '1rem' }}>
        <input className="eb-input" placeholder={`${t('cbsMod.recipientName')} / ${t('cbsMod.iban')}`} value={search} onChange={(e) => setSearch(e.target.value)} />
        <Button type="button" onClick={() => setEditing({})}>{t('cbsMod.addRecipient')}</Button>
      </div>
      {items.length === 0 && <EmptyState sentence={t('cbsMod.noRecipients')} />}
      {items.map((b) => (
        <div key={b.id} className="eb-card" style={{ marginBottom: '.5rem', display: 'flex', justifyContent: 'space-between', gap: '.5rem', flexWrap: 'wrap' }}>
          <div>
            <strong>{b.name}</strong>
            <div style={{ fontSize: '.85rem', color: 'var(--muted)' }}>{b.iban}{b.swiftBic ? ` · ${b.swiftBic}` : ''}</div>
          </div>
          {selectMode
            ? <Button type="button" onClick={() => onSelect?.(b)}>{t('cbsMod.select')}</Button>
            : <div style={{ display: 'flex', gap: '.4rem' }}>
                <Button variant="secondary" type="button" onClick={() => setEditing(b)}>{t('cbsMod.edit')}</Button>
                <Button variant="destructive" type="button" onClick={() => setDeleting(b)}>{t('cbsMod.delete')}</Button>
              </div>}
        </div>
      ))}
      {editing && <RecipientForm value={editing} onCancel={() => setEditing(null)} onSaved={() => { setEditing(null); load(); }} />}
      <ConfirmationDialog open={deleting !== null} destructive sentence={t('cbsMod.deleteConfirm')}
        onCancel={() => setDeleting(null)}
        onConfirm={async () => {
          try { await cbsApi.deleteBeneficiary(deleting!.id); } catch (e) { setError(errorText(e)); }
          setDeleting(null); load();
        }} />
    </div>
  );
}

function RecipientForm({ value, onCancel, onSaved }: { value: Partial<Beneficiary>; onCancel: () => void; onSaved: () => void }) {
  const { t } = useTranslation();
  const [name, setName] = useState(value.name ?? '');
  const [iban, setIban] = useState(value.iban ?? '');
  const [bic, setBic] = useState(value.swiftBic ?? '');
  const [error, setError] = useState<string | null>(null);

  async function save() {
    if (!name.trim()) return setError(t('cbsMod.nameRequired'));
    if (!isValidIban(iban)) return setError(t('cbsMod.invalidIban'));
    try {
      await cbsApi.saveBeneficiary({ name, iban, swiftBic: bic || undefined }, value.id);
      onSaved();
    } catch (e) { setError(errorText(e)); }
  }

  return (
    <div className="eb-modal-backdrop" role="dialog" aria-modal="true">
      <div className="eb-modal">
        <div className="eb-field"><label className="eb-label">{t('cbsMod.recipientName')}</label>
          <input className="eb-input" maxLength={70} value={name} onChange={(e) => setName(e.target.value)} /></div>
        <div className="eb-field"><label className="eb-label">{t('cbsMod.iban')}</label>
          <input className="eb-input" value={iban} onChange={(e) => setIban(e.target.value)} /></div>
        <div className="eb-field"><label className="eb-label">{t('cbsMod.bic')}</label>
          <input className="eb-input" maxLength={11} value={bic} onChange={(e) => setBic(e.target.value)} /></div>
        <FieldError message={error} />
        <div style={{ display: 'flex', gap: '.6rem', justifyContent: 'flex-end' }}>
          <Button variant="secondary" type="button" onClick={onCancel}>{t('common.cancel')}</Button>
          <Button type="button" onClick={save}>{t('cbsMod.save')}</Button>
        </div>
      </div>
    </div>
  );
}
