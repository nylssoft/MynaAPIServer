# Markdown example

## Formatting

Use standard Markdown for **bold**, *emphasis*, lists, links, and images. The API renders Markdown as HTML; the client decides how to display it.

- [Return to the sample welcome page](/desktop/?page=welcome)
- [MynaAPIServer documentation](https://github.com/nylssoft/MynaAPIServer)

![Sample landscape](/images/sample/heimgartengrat.jpg)

The portal link assumes TsMynaPortal is deployed at `/desktop/` on the same origin. The image is served by this API; route `/images/sample/` to the server if the portal uses a reverse proxy.

## Configure pages

The following is an excerpt of the `PwdMan` section in `appsettings.json`. Paths are relative to the server's working directory:

```json
{
  "StartPage": "welcome",
  "Markdown": [
    {
      "Id": "welcome",
      "Content": "sampledata/Welcome.md",
      "Languages": [
        { "Language": "de", "Content": "sampledata/Welcome-de.md" }
      ]
    },
    { "Id": "example", "Content": "sampledata/Example.md" }
  ]
}
```

Request `/api/pwdman/markdown/welcome?locale=de-DE` for the German version, or open `/desktop/?page=welcome` in the portal. The portal uses its selected language; the API returns rendered HTML as a JSON string.

A numeric `Content` value can instead refer to a Markdown document ID. Set appropriate document sharing permissions before publishing it. Access restrictions apply to the whole configured page or document, not individual sections: use the configuration's `Role` field for a file-backed page, or the document's access role for a stored page. Do not put private content in a public page.

## Slideshow and configuration

`PwdMan:SlideShowPublicPhotos` and `PwdMan:SlideShowFamilyPhotos` select JSON photo lists. The slideshow client is deployed separately; image URLs must be accessible to it.

See the [server README](https://github.com/nylssoft/MynaAPIServer#readme) for current deployment, security, and email configuration. Do not put secrets in Markdown pages or committed configuration.
