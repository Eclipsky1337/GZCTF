import { Box, Center, Paper, ScrollArea, Stack, Text, em } from '@mantine/core'
import { FC, useState } from 'react'
import { ErrorBoundary } from 'react-error-boundary'
import { useTranslation } from 'react-i18next'
import { Document, Page, pdfjs } from 'react-pdf'
// oxlint-disable-next-line import/default -- Vite's `?url` module always has a default export
import pdfWorkerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url'
import 'react-pdf/dist/Page/AnnotationLayer.css'
import 'react-pdf/dist/Page/TextLayer.css'
import { showErrorMsg } from '@Utils/Shared'
import classes from '@Styles/PDFViewer.module.css'

// `import.meta.url` is unavailable in the IIFE bundle used for WebVPN compatibility,
// so let Vite emit the worker as an asset and reference the emitted URL instead.
pdfjs.GlobalWorkerOptions.workerSrc = pdfWorkerUrl

interface PDFViewerProps {
  url?: string
  height?: number | string
}

export const PDFViewer: FC<PDFViewerProps> = ({ url, height }) => {
  const [numPages, setNumPages] = useState(0)
  const { t } = useTranslation()

  const h = height ? em(height) : 'calc(100vh - 110px)'
  // tracked as state via a callback ref so the measurement is not read from a ref during render
  const [container, setContainer] = useState<HTMLDivElement | null>(null)

  const renderWidth = Math.round(2480 / 3)
  const pageWidth = container?.offsetWidth ?? renderWidth
  const ratio = pageWidth / renderWidth

  return (
    <ErrorBoundary
      fallback={
        <Center mih={h}>
          <Text>{t('admin.content.games.writeups.pdf_fallback')}</Text>
        </Center>
      }
      onError={(e) => showErrorMsg(e, t)}
    >
      <Box
        className={classes.box}
        __vars={{
          '--pdf-height': h,
        }}
      >
        <ScrollArea h={h} className={classes.layout} type="never">
          <Document
            file={url}
            className={classes.doc}
            suspense={false}
            onLoadSuccess={({ numPages }) => {
              setNumPages(numPages)
            }}
            onLoadError={(e) => showErrorMsg(e, t)}
          >
            <Stack ref={setContainer}>
              {Array.from(Array.from({ length: numPages }), (_, index) => (
                <Paper className={classes.paper} key={`page_${index + 1}`}>
                  <Page width={renderWidth} scale={ratio} pageNumber={index + 1} renderAnnotationLayer={false} />
                </Paper>
              ))}
            </Stack>
          </Document>
        </ScrollArea>
      </Box>
    </ErrorBoundary>
  )
}
