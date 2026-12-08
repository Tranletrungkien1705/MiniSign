import React, { useState } from 'react';

export function VinaExportBar({
  onExportExcel,
  onExportPdf,
  onExportXml,
  excelUrl,
  pdfUrl,
  xmlUrl,
  excelLabel = 'Xuất Excel (.xlsx)',
  pdfLabel = 'In / Tải PDF',
  xmlLabel = 'XML TT78 / Hilo',
  extraActions = null
}) {
  const [busyFormat, setBusyFormat] = useState(null);

  const runAction = async (format, callback, url) => {
    if (callback) {
      try {
        setBusyFormat(format);
        await callback();
      } finally {
        setBusyFormat(null);
      }
      return;
    }

    if (url) {
      window.open(url, '_blank', 'noopener,noreferrer');
    }
  };

  return (
    <div className="vc-export-bar" role="toolbar" aria-label="Thanh xuất dữ liệu">
      {(onExportExcel || excelUrl) ? (
        <button
          type="button"
          className="vc-btn vc-btn-excel"
          onClick={() => runAction('xlsx', onExportExcel, excelUrl)}
          disabled={busyFormat === 'xlsx'}
        >
          <span>{busyFormat === 'xlsx' ? 'Đang xuất Excel...' : excelLabel}</span>
        </button>
      ) : null}

      {(onExportPdf || pdfUrl) ? (
        <button
          type="button"
          className="vc-btn vc-btn-pdf"
          onClick={() => runAction('pdf', onExportPdf, pdfUrl)}
          disabled={busyFormat === 'pdf'}
        >
          <span>{busyFormat === 'pdf' ? 'Đang tạo PDF...' : pdfLabel}</span>
        </button>
      ) : null}

      {(onExportXml || xmlUrl) ? (
        <button
          type="button"
          className="vc-btn vc-btn-xml"
          onClick={() => runAction('xml', onExportXml, xmlUrl)}
          disabled={busyFormat === 'xml'}
        >
          <span>{busyFormat === 'xml' ? 'Đang tạo XML...' : xmlLabel}</span>
        </button>
      ) : null}

      {extraActions}
    </div>
  );
}
