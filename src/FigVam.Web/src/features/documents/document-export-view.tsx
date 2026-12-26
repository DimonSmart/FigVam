import { t as translate } from "../../i18n/language";
import { createViewModel } from '../../app/view-model';
import { Menu } from '@base-ui/react/menu';
import { FileArchive, FileJson } from 'lucide-react';
import { StatusMessage, InlineError } from '../../ui/Feedback';

export type ExportFormat = 'document.json' | 'container.figvam';
interface ExportProps { access: string; disabled: boolean; status: string; error: string; download(format: ExportFormat): void }
function ExportCommands({ access, disabled, download }: ExportProps) {
  return <>
    <Menu.Item id="export-container" disabled={disabled} title={access} aria-describedby="export-access" onClick={() => download('container.figvam')}><FileArchive size={15} aria-hidden="true"/>{translate("Контейнер (.figvam)")}</Menu.Item>
    <Menu.Item id="export-json" disabled={disabled} title={access} aria-describedby="export-access" onClick={() => download('document.json')}><FileJson size={15} aria-hidden="true"/>JSON (.json)</Menu.Item>
    <span id="export-access" className="visually-hidden">{access}</span>
  </>;
}
function ExportFeedback({ status, error }:ExportProps) {
  return <><StatusMessage id="export-status">{status}</StatusMessage><InlineError id="export-error">{error}</InlineError></>;
}
export function createExportModel() {
  const commands=createViewModel(ExportCommands),feedback=createViewModel(ExportFeedback);
  return {Component:commands.Component,Feedback:feedback.Component,publish(props:ExportProps){commands.publish(props);feedback.publish(props);},clear(){commands.clear();feedback.clear();}};
}
