import * as sdk from './_toolbox/v1/sdk.js';
import * as kit from './kit/kit.js';

// Damit die Tests alles von außen aufrufen können.
Object.assign(window, { sdk, kit });
